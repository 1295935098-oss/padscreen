"""Build local-only test fixtures. The application project is never modified."""
from pathlib import Path
here = Path(__file__).resolve().parent
src = here.parent / 'src' / 'PadScreen.Windows'
out = here / 'obj' / 'fixtures'
out.mkdir(parents=True, exist_ok=True)
code = (src / 'DxgiCapture.cs').read_text(encoding='utf-8-sig')
code = code.replace('private OutputDuplication _duplication;', 'private GeneratedFeed _duplication;')
begin = code.index('        try\n        {',code.index('    private bool TryInit'))
end = code.index('            _monitorKey = monitor.DeviceName;',begin)
code = code[:begin] + """        try
        {
            _device = new Device(SharpDX.Direct3D.DriverType.Hardware, DeviceCreationFlags.BgraSupport);
            _context = _device.ImmediateContext;
            _duplication = new GeneratedFeed(_device);
""" + code[end:]
assert 'DuplicateOutput(' not in code and 'GeneratedFeed _duplication;' in code
(out / 'DxgiCapture.cs').write_text(code,encoding='utf-8')
code = (src / 'CaptureEngine.cs').read_text(encoding='utf-8-sig')
code = code.replace('Native.GetCursorInfo(ref ci)','GeneratedFeed.Cursor(ref ci)')
start = code.index('    private static bool CaptureScreen(')
end = code.index('    private string CursorSignature(', start)
code = code[:start] + """    private static bool CaptureScreen(Rectangle src, DibSurface surface) =>
        throw new InvalidOperationException("Physical capture disabled in generated fixture");

""" + code[end:]
assert 'Native.GetDC(' not in code
(out / 'CaptureEngine.cs').write_text(code,encoding='utf-8')
