// Optional Windows Media Foundation hardware path for the DXGI capture GPU.
// No cross-adapter copies, software MFTs, driver redistributables or frame queue.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11_4.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mftransform.h>
#include <mferror.h>
#include <strmif.h>
#include <codecapi.h>
#include <wrl/client.h>
#include <algorithm>
#include <cstring>
#include <memory>
#include <new>

using Microsoft::WRL::ComPtr;
#define API extern "C" __declspec(dllexport)
#define CHECK(call) do { HRESULT hr_ = (call); if (FAILED(hr_)) return hr_; } while(0)
namespace {
struct Candidates {
    IMFActivate** list{};
    UINT32 count{};
    ~Candidates() {
        for (UINT32 i=0; i<count; ++i) list[i]->Release();
        CoTaskMemFree(list);
    }
};

struct Encoder {
    ComPtr<IMFActivate> activation;
    ComPtr<IMFTransform> codec;
    ComPtr<IMFMediaEventGenerator> events;
    ComPtr<ICodecAPI> settings;
    ComPtr<IMFDXGIDeviceManager> manager;
    ComPtr<IMFVideoSampleAllocatorEx> pool;
    ComPtr<ID3D11VideoDevice> video;
    ComPtr<ID3D11VideoContext> context;
    ComPtr<ID3D11VideoProcessorEnumerator> modes;
    ComPtr<ID3D11VideoProcessor> processor;
    ComPtr<ID3D11VideoProcessorInputView> view;
    ComPtr<ID3D11Texture2D> source;
    DWORD inID{}, outID{};
    UINT width{}, height{}, fps{}, need{}, have{};
    LONGLONG index{};
    HANDLE timer{};
    bool co{}, mf{};

    void closeCodec() {
        if (codec) {
            codec->ProcessMessage(MFT_MESSAGE_NOTIFY_END_OF_STREAM, inID);
            codec->ProcessMessage(MFT_MESSAGE_COMMAND_FLUSH, 0);
            codec->ProcessMessage(MFT_MESSAGE_NOTIFY_END_STREAMING, 0);
            codec->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, 0);
        }
        settings.Reset(); events.Reset(); codec.Reset();
        if (activation) activation->ShutdownObject();
        activation.Reset();
    }
    ~Encoder() {
        closeCodec();
        if (pool) pool->UninitializeSampleAllocator();
        pool.Reset(); manager.Reset();
        if (timer) CloseHandle(timer);
        if (mf) MFShutdown();
        if (co) CoUninitialize();
    }
    HRESULT property(const GUID& key, UINT value, bool flag=false) {
        if (!settings) return E_NOINTERFACE;
        VARIANT v{};
        v.vt = flag ? VT_BOOL : VT_UI4;
        if (flag) v.boolVal = value ? VARIANT_TRUE : VARIANT_FALSE;
        else v.ulVal = value;
        return settings->SetValue(&key, &v);
    }
    HRESULT type(IMFMediaType* t, GUID subtype) {
        CHECK(t->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video));
        CHECK(t->SetGUID(MF_MT_SUBTYPE, subtype));
        CHECK(MFSetAttributeSize(t, MF_MT_FRAME_SIZE, width, height));
        CHECK(MFSetAttributeRatio(t, MF_MT_FRAME_RATE, fps, 1));
        CHECK(MFSetAttributeRatio(t, MF_MT_PIXEL_ASPECT_RATIO, 1, 1));
        CHECK(t->SetUINT32(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive));
        t->SetUINT32(MF_MT_VIDEO_PRIMARIES, MFVideoPrimaries_BT709);
        t->SetUINT32(MF_MT_YUV_MATRIX, MFVideoTransferMatrix_BT709);
        t->SetUINT32(MF_MT_VIDEO_NOMINAL_RANGE, MFNominalRange_16_235);
        return S_OK;
    }
    HRESULT configure(IMFActivate* item, IMFMediaType* in, IMFMediaType* out, UINT bits) {
        activation = item;
        CHECK(item->ActivateObject(IID_PPV_ARGS(&codec)));
        ComPtr<IMFAttributes> attrs;
        CHECK(codec->GetAttributes(&attrs));
        CHECK(attrs->SetUINT32(MF_TRANSFORM_ASYNC_UNLOCK, TRUE));
        if (!MFGetAttributeUINT32(attrs.Get(),MF_SA_D3D11_AWARE,FALSE)) return E_NOINTERFACE;
        attrs->SetUINT32(MF_LOW_LATENCY,TRUE);
        CHECK(codec.As(&events));
        codec.As(&settings);
        inID = outID = 0;
        HRESULT ids = codec->GetStreamIDs(1,&inID,1,&outID);
        if (ids != E_NOTIMPL && FAILED(ids)) return ids;
        CHECK(codec->ProcessMessage(MFT_MESSAGE_SET_D3D_MANAGER, reinterpret_cast<ULONG_PTR>(manager.Get())));
        property(CODECAPI_AVLowLatencyMode,1,true);
        property(CODECAPI_AVEncCommonRateControlMode,eAVEncCommonRateControlMode_CBR);
        property(CODECAPI_AVEncMPVDefaultBPictureCount,0);
        property(CODECAPI_AVEncCommonQualityVsSpeed,10);
        property(CODECAPI_AVEncCommonMeanBitRate,bits);
        CHECK(codec->SetOutputType(outID,out,0));
        CHECK(codec->SetInputType(inID,in,0));
        CHECK(codec->ProcessMessage(MFT_MESSAGE_NOTIFY_BEGIN_STREAMING,0));
        return codec->ProcessMessage(MFT_MESSAGE_NOTIFY_START_OF_STREAM,0);
    }
    HRESULT open(ID3D11Device* device, UINT bits) {
        HRESULT init=CoInitializeEx(nullptr,COINIT_MULTITHREADED);
        if (FAILED(init) && init!=RPC_E_CHANGED_MODE) return init;
        co=SUCCEEDED(init);
        CHECK(MFStartup(MF_VERSION, MFSTARTUP_LITE));
        mf=true;
        ComPtr<IDXGIDevice> dx;
        CHECK(device->QueryInterface(IID_PPV_ARGS(&dx)));
        ComPtr<IDXGIAdapter> adapter;
        CHECK(dx->GetAdapter(&adapter));
        DXGI_ADAPTER_DESC desc{};
        CHECK(adapter->GetDesc(&desc));
        ComPtr<IMFAttributes> filter;
        CHECK(MFCreateAttributes(&filter,1));
        CHECK(filter->SetBlob(MFT_ENUM_ADAPTER_LUID,reinterpret_cast<BYTE*>(&desc.AdapterLuid),sizeof(LUID)));
        Candidates candidates;
        MFT_REGISTER_TYPE_INFO inFormat{MFMediaType_Video,MFVideoFormat_NV12};
        MFT_REGISTER_TYPE_INFO outFormat{MFMediaType_Video,MFVideoFormat_H264};
        CHECK(MFTEnum2(MFT_CATEGORY_VIDEO_ENCODER,MFT_ENUM_FLAG_HARDWARE | MFT_ENUM_FLAG_SORTANDFILTER,
            &inFormat,&outFormat,filter.Get(),&candidates.list,&candidates.count));
        if (!candidates.count) return MF_E_TOPO_CODEC_NOT_FOUND;
        ComPtr<ID3D11DeviceContext> immediate;
        device->GetImmediateContext(&immediate);
        ComPtr<ID3D11Multithread> thread;
        CHECK(immediate.As(&thread));
        thread->SetMultithreadProtected(TRUE);
        CHECK(device->QueryInterface(IID_PPV_ARGS(&video)));
        CHECK(immediate.As(&context));
        D3D11_VIDEO_PROCESSOR_CONTENT_DESC content{};
        content.InputFrameFormat=D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
        content.InputWidth=content.OutputWidth=width;
        content.InputHeight=content.OutputHeight=height;
        content.InputFrameRate=content.OutputFrameRate=DXGI_RATIONAL{fps,1};
        content.Usage=D3D11_VIDEO_USAGE_OPTIMAL_SPEED;
        CHECK(video->CreateVideoProcessorEnumerator(&content,&modes));
        CHECK(video->CreateVideoProcessor(modes.Get(),0,&processor));
        context->VideoProcessorSetStreamAutoProcessingMode(processor.Get(),0,FALSE);
        context->VideoProcessorSetStreamFrameFormat(processor.Get(),0,D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE);
        D3D11_VIDEO_PROCESSOR_COLOR_SPACE rgb{}, yuv{};
        rgb.Nominal_Range=D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255;
        yuv.YCbCr_Matrix=1;
        yuv.Nominal_Range=D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;
        context->VideoProcessorSetStreamColorSpace(processor.Get(),0,&rgb);
        context->VideoProcessorSetOutputColorSpace(processor.Get(),&yuv);
        UINT token{};
        CHECK(MFCreateDXGIDeviceManager(&token,&manager));
        CHECK(manager->ResetDevice(device,token));
        ComPtr<IMFMediaType> in,out;
        CHECK(MFCreateMediaType(&in)); CHECK(MFCreateMediaType(&out));
        CHECK(type(in.Get(),MFVideoFormat_NV12));
        CHECK(type(out.Get(),MFVideoFormat_H264));
        CHECK(out->SetUINT32(MF_MT_AVG_BITRATE,bits));
        CHECK(out->SetUINT32(MF_MT_MPEG2_PROFILE,eAVEncH264VProfile_Main));
        in->SetUINT32(MF_MT_DEFAULT_STRIDE,width);
        in->SetUINT32(MF_MT_SAMPLE_SIZE,width*height*3/2);
        in->SetUINT32(MF_MT_FIXED_SIZE_SAMPLES,TRUE);
        CHECK(MFCreateVideoSampleAllocatorEx(IID_PPV_ARGS(&pool)));
        CHECK(pool->SetDirectXManager(manager.Get()));
        ComPtr<IMFAttributes> attrs;
        CHECK(MFCreateAttributes(&attrs,2));
        CHECK(attrs->SetUINT32(MF_SA_D3D11_BINDFLAGS,D3D11_BIND_RENDER_TARGET));
        // The allocator only recycles a surface once the driver has released it.
        CHECK(pool->InitializeSampleAllocatorEx(2,6,attrs.Get(),in.Get()));
        timer=CreateWaitableTimerExW(nullptr,nullptr,2,TIMER_MODIFY_STATE|SYNCHRONIZE);
        HRESULT last=E_FAIL;
        for (UINT i=0;i<candidates.count;++i) {
            last=configure(candidates.list[i],in.Get(),out.Get(),bits);
            if (SUCCEEDED(last)) return S_OK;
            closeCodec();
        }
        return last;
    }

    HRESULT convert(ID3D11Texture2D* texture, IMFSample* sample) {
        if (source.Get()!=texture) {
            D3D11_TEXTURE2D_DESC d{};
            texture->GetDesc(&d);
            if (d.Width!=width || d.Height!=height || d.Format!=DXGI_FORMAT_B8G8R8A8_UNORM) return E_INVALIDARG;
            D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC info{};
            info.ViewDimension=D3D11_VPIV_DIMENSION_TEXTURE2D;
            view.Reset();
            CHECK(video->CreateVideoProcessorInputView(texture,modes.Get(),&info,&view));
            source=texture;
        }
        ComPtr<IMFMediaBuffer> buffer;
        CHECK(sample->GetBufferByIndex(0,&buffer));
        ComPtr<IMFDXGIBuffer> dx;
        CHECK(buffer.As(&dx));
        ComPtr<ID3D11Texture2D> target;
        CHECK(dx->GetResource(IID_PPV_ARGS(&target)));
        D3D11_TEXTURE2D_DESC desc{};
        target->GetDesc(&desc);
        D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC out{};
        if (desc.ArraySize>1) {
            out.ViewDimension=D3D11_VPOV_DIMENSION_TEXTURE2DARRAY;
            out.Texture2DArray.ArraySize=1;
            CHECK(dx->GetSubresourceIndex(&out.Texture2DArray.FirstArraySlice));
        } else out.ViewDimension=D3D11_VPOV_DIMENSION_TEXTURE2D;
        ComPtr<ID3D11VideoProcessorOutputView> targetView;
        CHECK(video->CreateVideoProcessorOutputView(target.Get(),modes.Get(),&out,&targetView));
        D3D11_VIDEO_PROCESSOR_STREAM stream{};
        stream.Enable=TRUE;
        stream.pInputSurface=view.Get();
        CHECK(context->VideoProcessorBlt(processor.Get(),targetView.Get(),0,1,&stream));
        CHECK(buffer->SetCurrentLength(width*height*3/2));
        CHECK(sample->SetSampleTime(index*10000000LL/fps));
        return sample->SetSampleDuration(10000000LL/fps);
    }

    // Count both event types. A driver may request another input while the
    // first picture is pending. Never queue it or let reordering add latency.
    HRESULT wait(bool output, ULONGLONG deadline) {
        UINT& wanted=output?have:need;
        while (!wanted) {
            if (GetTickCount64()>=deadline) return HRESULT_FROM_WIN32(WAIT_TIMEOUT);
            ComPtr<IMFMediaEvent> ev;
            HRESULT hr=events->GetEvent(MF_EVENT_FLAG_NO_WAIT,&ev);
            if (hr==MF_E_NO_EVENTS_AVAILABLE) {
                LARGE_INTEGER delay{}; delay.QuadPart=-2000;
                if (timer && SetWaitableTimer(timer,&delay,0,nullptr,nullptr,FALSE))
                    WaitForSingleObject(timer,2);
                else Sleep(1);
                continue;
            }
            CHECK(hr);
            HRESULT status{};
            CHECK(ev->GetStatus(&status)); CHECK(status);
            MediaEventType type{};
            CHECK(ev->GetType(&type));
            if (type==METransformNeedInput) ++need;
            else if (type==METransformHaveOutput) ++have;
            else if (type==MEError) return E_FAIL;
        }
        --wanted;
        return S_OK;
    }

    HRESULT picture(ID3D11Texture2D* texture, bool key, BYTE* dst, DWORD capacity, DWORD* written) {
        ULONGLONG deadline=GetTickCount64()+(index==0?750:150);
        CHECK(wait(false,deadline));
        ComPtr<IMFSample> sample;
        CHECK(pool->AllocateSample(&sample));
        CHECK(convert(texture,sample.Get()));
        if (key && index) property(CODECAPI_AVEncVideoForceKeyFrame,1);
        CHECK(codec->ProcessInput(inID,sample.Get(),0));
        ++index;
        sample.Reset();
        CHECK(wait(true,deadline));
        MFT_OUTPUT_STREAM_INFO info{};
        CHECK(codec->GetOutputStreamInfo(outID,&info));
        ComPtr<IMFSample> received;
        MFT_OUTPUT_DATA_BUFFER out{};
        out.dwStreamID=outID;
        if (!(info.dwFlags & (MFT_OUTPUT_STREAM_PROVIDES_SAMPLES|MFT_OUTPUT_STREAM_CAN_PROVIDE_SAMPLES))) {
            ComPtr<IMFMediaBuffer> mem;
            CHECK(MFCreateSample(&received));
            CHECK(MFCreateAlignedMemoryBuffer(std::max(info.cbSize,capacity),info.cbAlignment,&mem));
            CHECK(received->AddBuffer(mem.Get()));
            out.pSample=received.Get();
        }
        DWORD flags{};
        HRESULT hr=codec->ProcessOutput(0,1,&out,&flags);
        if (out.pEvents) out.pEvents->Release();
        if (!received && out.pSample) received.Attach(out.pSample);
        CHECK(hr);
        if (!received || (out.dwStatus & MFT_OUTPUT_DATA_BUFFER_INCOMPLETE)) return E_FAIL;
        ComPtr<IMFMediaBuffer> buf;
        CHECK(received->ConvertToContiguousBuffer(&buf));
        BYTE* data=nullptr;
        DWORD n{};
        CHECK(buf->Lock(&data,nullptr,&n));
        if (n && n<=capacity && data) { std::memcpy(dst,data,n); *written=n; }
        buf->Unlock();
        return *written ? S_OK : E_FAIL;
    }
};
}

API int __cdecl PsMfOpen(ID3D11Device* device,int w,int h,int fps,int bits,Encoder** out) noexcept {
    if (!device || !out || w<320 || h<128 || w>4096 || h>4096 || ((w|h)&1) ||
        fps<5 || fps>120 || bits<4000000 || bits>90000000) return E_INVALIDARG;
    *out=nullptr;
    try {
        auto e=std::make_unique<Encoder>();
        e->width=w; e->height=h; e->fps=fps;
        HRESULT result=e->open(device,bits);
        if (FAILED(result)) return result;
        *out=e.release();
        return 0;
    } catch (...) {return E_FAIL;}
}
API int __cdecl PsMfEncode(Encoder* e,ID3D11Texture2D* frame,int key,BYTE* dst,int capacity) noexcept {
    if (!e || !frame || !dst || capacity<1) return E_INVALIDARG;
    try {
        DWORD n{};
        HRESULT hr=e->picture(frame,key!=0,dst,capacity,&n);
        if (hr==HRESULT_FROM_WIN32(WAIT_TIMEOUT)) return -999;
        return FAILED(hr)?hr:static_cast<int>(n);
    } catch (...) {return E_FAIL;}
}
API int __cdecl PsMfHeader(Encoder* e,BYTE* dst,int capacity) noexcept {
    if (!e || !dst || capacity<1) return 0;
    ComPtr<IMFMediaType> t;
    UINT32 count{};
    if (FAILED(e->codec->GetOutputCurrentType(e->outID,&t)) ||
        FAILED(t->GetBlob(MF_MT_MPEG_SEQUENCE_HEADER,dst,capacity,&count))) return 0;
    return static_cast<int>(count);
}
API int __cdecl PsMfBitrate(Encoder* e,int bits) noexcept {
    if (!e || bits<4000000 || bits>90000000) return E_INVALIDARG;
    return e->property(CODECAPI_AVEncCommonMeanBitRate,bits);
}
API void __cdecl PsMfClose(Encoder* e) noexcept {delete e;}
