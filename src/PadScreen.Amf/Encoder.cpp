// PadScreen x64 D3D11 -> AMD AMF AVC. Only the public AMF headers are
// used at build time. The AMD runtime must come from the display driver.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <core/Factory.h>
#include <components/VideoEncoderVCE.h>
#include <components/ColorSpace.h>
#include <cstring>
#include <new>

using namespace amf;
#define EXPORT extern "C" __declspec(dllexport)

namespace {
struct Encoder final {
    HMODULE library{};
    HANDLE waitTimer{};
    AMFContextPtr context;
    AMFComponentPtr codec;
    int width{}, height{}, fps{};
    amf_pts index{};

    ~Encoder() {
        if (waitTimer) CloseHandle(waitTimer);
        if (codec) { codec->Terminate(); codec.Release(); }
        if (context) { context->Terminate(); context.Release(); }
        if (library) FreeLibrary(library);
    }

    int open(ID3D11Device* device, int bits) {
        library = LoadLibraryExW(AMF_DLL_NAME, nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!library) return -100;
        // Windows 10 1803+: a private, high-resolution wait. Sleep(1) can
        // consume most of a 60 Hz interval when the host is occluded.
        waitTimer = CreateWaitableTimerExW(nullptr, nullptr, 0x2, TIMER_MODIFY_STATE | SYNCHRONIZE);
        auto init = reinterpret_cast<AMFInit_Fn>(GetProcAddress(library, AMF_INIT_FUNCTION_NAME));
        auto version = reinterpret_cast<AMFQueryVersion_Fn>(GetProcAddress(library, AMF_QUERY_VERSION_FUNCTION_NAME));
        amf_uint64 runtime = 0;
        if (!init || !version || version(&runtime) != AMF_OK || AMF_GET_MAJOR_VERSION(runtime) != 1) return -101;
        AMFFactory* factory = nullptr;
        if (init(runtime < AMF_FULL_VERSION ? runtime : AMF_FULL_VERSION, &factory) != AMF_OK || !factory) return -102;
        AMF_RESULT r = factory->CreateContext(&context);
        if (r != AMF_OK) return -200 - r;
        r = context->InitDX11(device);
        if (r != AMF_OK) return -300 - r;
        r = factory->CreateComponent(context, AMFVideoEncoderVCE_AVC, &codec);
        if (r != AMF_OK) return -400 - r;
        auto set = [this](const wchar_t* key, amf_int64 value) { return codec->SetProperty(key, value); };
        if (set(AMF_VIDEO_ENCODER_USAGE, AMF_VIDEO_ENCODER_USAGE_ULTRA_LOW_LATENCY) != AMF_OK) return -500;
        set(AMF_VIDEO_ENCODER_PROFILE, AMF_VIDEO_ENCODER_PROFILE_HIGH);
        int mb = ((width + 15) / 16) * ((height + 15) / 16);
        int level = mb <= 8704 && mb * fps <= 522240 && bits <= 62500000 ? 42 :
                    mb <= 22080 && mb * fps <= 589824 ? 50 : mb * fps <= 983040 ? 51 : 52;
        set(AMF_VIDEO_ENCODER_PROFILE_LEVEL, level);
        set(AMF_VIDEO_ENCODER_QUALITY_PRESET, AMF_VIDEO_ENCODER_QUALITY_PRESET_SPEED);
        set(AMF_VIDEO_ENCODER_RATE_CONTROL_METHOD, AMF_VIDEO_ENCODER_RATE_CONTROL_METHOD_CBR);
        codec->SetProperty(AMF_VIDEO_ENCODER_LOWLATENCY_MODE, true);
        codec->SetProperty(AMF_VIDEO_ENCODER_PRE_ANALYSIS_ENABLE, false);
        codec->SetProperty(AMF_VIDEO_ENCODER_INPUT_FULL_RANGE_COLOR, true);
        codec->SetProperty(AMF_VIDEO_ENCODER_OUTPUT_FULL_RANGE_COLOR, false);
        set(AMF_VIDEO_ENCODER_OUTPUT_COLOR_PROFILE, AMF_VIDEO_CONVERTER_COLOR_PROFILE_709);
        set(AMF_VIDEO_ENCODER_OUTPUT_COLOR_PRIMARIES, AMF_COLOR_PRIMARIES_BT709);
        set(AMF_VIDEO_ENCODER_OUTPUT_MATRIX_COEFF, AMF_COLOR_MATRIX_COEFF_BT_709);
        set(AMF_VIDEO_ENCODER_B_PIC_PATTERN, 0);
        set(AMF_VIDEO_ENCODER_IDR_PERIOD, 0);
        codec->SetProperty(AMF_VIDEO_ENCODER_RATE_CONTROL_SKIP_FRAME_ENABLE, false);
        codec->SetProperty(AMF_VIDEO_ENCODER_FILLER_DATA_ENABLE, false);
        codec->SetProperty(AMF_VIDEO_ENCODER_ENFORCE_HRD, false);
        if (codec->SetProperty(AMF_VIDEO_ENCODER_FRAMESIZE, AMFConstructSize(width, height)) != AMF_OK) return -501;
        if (codec->SetProperty(AMF_VIDEO_ENCODER_FRAMERATE, AMFConstructRate(fps, 1)) != AMF_OK) return -502;
        if (set(AMF_VIDEO_ENCODER_TARGET_BITRATE, bits) != AMF_OK) return -503;
        set(AMF_VIDEO_ENCODER_VBV_BUFFER_SIZE, 3 * bits / fps);
        set(AMF_VIDEO_ENCODER_QUERY_TIMEOUT, 8);
        r = codec->Init(AMF_SURFACE_BGRA, width, height);
        return r == AMF_OK ? 0 : -600 - r;
    }

    int encode(ID3D11Texture2D* input, bool refresh, unsigned char* dst, int capacity) {
        D3D11_TEXTURE2D_DESC d{};
        input->GetDesc(&d);
        if (d.Width != (UINT)width || d.Height != (UINT)height || d.Format != DXGI_FORMAT_B8G8R8A8_UNORM) return -700;
        AMFSurfacePtr surface;
        AMF_RESULT r = context->CreateSurfaceFromDX11Native(input, &surface, nullptr);
        if (r != AMF_OK) return -710 - r;
        surface->SetPts(index * AMF_SECOND / fps);
        surface->SetDuration(AMF_SECOND / fps);
        if (refresh || !index) {
            if (surface->SetProperty(AMF_VIDEO_ENCODER_FORCE_PICTURE_TYPE,
                                     (amf_int64)AMF_VIDEO_ENCODER_PICTURE_TYPE_IDR) != AMF_OK) return -780;
            surface->SetProperty(AMF_VIDEO_ENCODER_INSERT_SPS, true);
            surface->SetProperty(AMF_VIDEO_ENCODER_INSERT_PPS, true);
        }
        ++index;
        r = codec->SubmitInput(surface);
        if (r != AMF_OK) return -800 - r;
        // No reordering, look-ahead, or extra submitted frame. Bound the
        // wait even on drivers that do not implement the query timeout.
        AMFDataPtr data;
        ULONGLONG deadline = GetTickCount64() + (index == 1 ? 500 : 120);
        do {
            r = codec->QueryOutput(&data);
            if (r == AMF_OK && data) break;
            if (r != AMF_REPEAT && r != AMF_OK) return -900 - r;
            if (GetTickCount64() >= deadline) return -999;
            LARGE_INTEGER period{};
            period.QuadPart = -1800; // 180 us, relative
            if (waitTimer && SetWaitableTimer(waitTimer, &period, 0, nullptr, nullptr, FALSE))
                WaitForSingleObject(waitTimer, 2);
            else Sleep(1);
        } while (true);
        AMFBufferPtr buffer(data);
        if (!buffer || !buffer->GetNative() || buffer->GetSize() == 0 || buffer->GetSize() > (amf_size)capacity)
            return -1000;
        int n = (int)buffer->GetSize();
        std::memcpy(dst, buffer->GetNative(), n);
        return n;
    }
};
}

EXPORT int __cdecl PsOpen(ID3D11Device* device, int w, int h, int fps, int bits, Encoder** out) noexcept {
    if (!out || !device || w < 1 || h < 1 || fps < 1 || bits < 1) return -1;
    *out = nullptr;
    Encoder* e = nullptr;
    try {
        e = new Encoder();
        e->width = w; e->height = h; e->fps = fps;
        int result = e->open(device, bits);
        if (result) { delete e; return result; }
        *out = e;
        return 0;
    } catch (...) { delete e; return -2; }
}

EXPORT int __cdecl PsEncode(Encoder* e, ID3D11Texture2D* bgra, int refresh, unsigned char* dst, int capacity) noexcept {
    if (!e || !bgra || !dst || capacity < 1) return -1;
    try { return e->encode(bgra, refresh != 0, dst, capacity); }
    catch (...) { return -2; }
}

// Dynamic AMF property. Called on the encoder thread between completed
// pictures so an adjustment never tears down the H.264 reference chain.
EXPORT int __cdecl PsSetBitrate(Encoder* e, int bits) noexcept {
    if (!e || bits < 4000000 || bits > 90000000) return -1;
    try {
        if (!e->codec) return -1;
        auto result = e->codec->SetProperty(AMF_VIDEO_ENCODER_TARGET_BITRATE, (amf_int64)bits);
        return result == AMF_OK ? 0 : -1000 - (int)result;
    } catch (...) { return -2; }
}

EXPORT void __cdecl PsClose(Encoder* e) noexcept { delete e; }
