using System;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AstroHybrid.App.Services
{
    // PlayStation-style HDR calibration on the game's display: three screens in HDR10, the symbol at 10,000 nits
    // inside a field at the value being chosen. Raising the field until the symbol disappears finds where the
    // display stops getting brighter: first a small area (peak), then the whole screen (full frame); the third
    // screen picks the brightness of menus and HUD (paper white). It runs as its own process
    // (AstroHybrid.exe --hdr-calibrate <result file> <peak> <full frame> <paper white>) so a graphics driver
    // problem cannot take the launcher down.
    public sealed class HdrCalibrationResult
    {
        public int Peak { get; set; }
        public int FullFrame { get; set; }
        public int PaperWhite { get; set; }

        public string Serialize() => string.Format(CultureInfo.InvariantCulture,
            "peak={0}\nfullframe={1}\npaperwhite={2}\n", Peak, FullFrame, PaperWhite);

        public static HdrCalibrationResult? Parse(string text)
        {
            var result = new HdrCalibrationResult();
            var found = 0;
            foreach (var line in text.Split('\n'))
            {
                var pair = line.Trim().Split('=');
                if (pair.Length != 2 || !int.TryParse(pair[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)) continue;
                switch (pair[0])
                {
                    case "peak": result.Peak = value; found |= 1; break;
                    case "fullframe": result.FullFrame = value; found |= 2; break;
                    case "paperwhite": result.PaperWhite = value; found |= 4; break;
                }
            }
            if (found != 7) return null;
            result.Peak = Math.Max(HdrOptions.MinPeak, Math.Min(HdrOptions.MaxPeak, result.Peak));
            result.FullFrame = Math.Max(HdrOptions.MinFullFrame, Math.Min(result.Peak, result.FullFrame));
            result.PaperWhite = HdrOptions.EffectivePaperWhite(result.PaperWhite);
            return result;
        }
    }

    public static class HdrCalibration
    {
        public const string Argument = "--hdr-calibrate";

        // Exit codes: 0 saved, 1 cancelled, 2 no HDR display, 3 graphics error.
        public static int Run(string[] args)
        {
            if (args.Length < 2) return 3;
            var resultPath = args[1];
            int Arg(int index, int fallback) =>
                args.Length > index && int.TryParse(args[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : fallback;

            var display = HdrDisplay.Primary();
            if (display == null || !display.HdrOn) return 2;
            var start = new HdrCalibrationResult
            {
                Peak = (int)Math.Round(HdrOptions.EffectivePeak(Arg(2, 0), display)),
                FullFrame = (int)Math.Round(HdrOptions.EffectiveFullFrame(Arg(3, 0), Arg(2, 0), display)),
                PaperWhite = HdrOptions.EffectivePaperWhite(Arg(4, HdrOptions.DefaultPaperWhite)),
            };
            start.Peak = Math.Max(HdrOptions.MinPeak, Math.Min(HdrOptions.MaxPeak, start.Peak));
            start.FullFrame = Math.Max(HdrOptions.MinFullFrame, Math.Min(start.Peak, start.FullFrame));
            try
            {
                using var form = new CalibrationForm(display, start);
                form.ShowDialog();
                if (form.Error != null)
                {
                    TryWrite(resultPath + ".error", form.Error);
                    return 3;
                }
                if (!form.Saved) return 1;
                File.WriteAllText(resultPath, form.Values.Serialize());
                return 0;
            }
            catch (Exception ex)
            {
                TryWrite(resultPath + ".error", ex.ToString());
                return 3;
            }
        }

        private static void TryWrite(string path, string text)
        {
            try { File.WriteAllText(path, text); } catch (Exception) { }
        }

        // One screen of the calibration, filled as R10G10B10A2 PQ texels. Pure: tests check the pattern values.
        internal static void FillPattern(uint[] texels, int width, int height, int step, HdrCalibrationResult values)
        {
            var black = HdrOptions.PackPqGrey(0);
            var symbol = HdrOptions.PackPqGrey(10000);
            for (var i = 0; i < texels.Length; i++) texels[i] = black;
            var band = TextBandHeight(height);
            switch (step)
            {
                case 0:
                {
                    // Small area (about 10% of the screen): the display's peak on highlights.
                    var size = (int)(Math.Sqrt(0.10 * width * height));
                    var left = (width - size) / 2;
                    var top = Math.Max(0, (height - band - size) / 2);
                    FillRect(texels, width, left, top, size, size, HdrOptions.PackPqGrey(values.Peak));
                    DrawSymbol(texels, width, left + size / 2, top + size / 2, size / 4, symbol);
                    break;
                }
                case 1:
                {
                    // Everything but the text band: the display's sustained full-screen brightness.
                    FillRect(texels, width, 0, 0, width, height - band, HdrOptions.PackPqGrey(values.FullFrame));
                    var size = Math.Min(width, height) / 4;
                    DrawSymbol(texels, width, width / 2, (height - band) / 2, size / 2, symbol);
                    break;
                }
                default:
                {
                    // Paper white: menu panels and text at the chosen white over a dim scene-like gradient.
                    var top = height / 8;
                    var sceneHeight = height - band - top * 2;
                    for (var y = 0; y < sceneHeight; y++)
                    {
                        var nits = 0.5 + 40.0 * y / Math.Max(1, sceneHeight - 1);
                        FillRect(texels, width, width / 10, top + y, width * 8 / 10, 1, HdrOptions.PackPqGrey(nits));
                    }
                    var white = HdrOptions.PackPqGrey(values.PaperWhite);
                    var panelWidth = width / 4;
                    var panelHeight = sceneHeight / 3;
                    FillRect(texels, width, width / 2 - panelWidth / 2, top + sceneHeight / 2 - panelHeight / 2, panelWidth, panelHeight / 8, white);
                    FillRect(texels, width, width / 2 - panelWidth / 2, top + sceneHeight / 2 + panelHeight / 3, panelWidth, panelHeight / 8, white);
                    DrawSymbol(texels, width, width / 2, top + sceneHeight / 2, panelHeight / 6, white);
                    break;
                }
            }
        }

        internal static int TextBandHeight(int height) => Math.Max(120, height / 6);

        private static void FillRect(uint[] texels, int width, int left, int top, int w, int h, uint value)
        {
            var height = texels.Length / width;
            for (var y = Math.Max(0, top); y < Math.Min(height, top + h); y++)
            {
                var row = y * width;
                for (var x = Math.Max(0, left); x < Math.Min(width, left + w); x++) texels[row + x] = value;
            }
        }

        // A ring with a cross: thin lines, like the console's symbol, easy to lose once the field clips.
        private static void DrawSymbol(uint[] texels, int width, int cx, int cy, int radius, uint value)
        {
            var height = texels.Length / width;
            var thickness = Math.Max(3, radius / 10);
            for (var y = cy - radius; y <= cy + radius; y++)
            {
                if (y < 0 || y >= height) continue;
                for (var x = cx - radius; x <= cx + radius; x++)
                {
                    if (x < 0 || x >= width) continue;
                    var dx = x - cx;
                    var dy = y - cy;
                    var d = Math.Sqrt(dx * dx + dy * dy);
                    var ring = Math.Abs(d - radius * 0.8) <= thickness / 2.0;
                    var cross = d <= radius * 0.55 && (Math.Abs(dx) <= thickness / 2 || Math.Abs(dy) <= thickness / 2);
                    if (ring || cross) texels[y * width + x] = value;
                }
            }
        }

        private sealed class CalibrationForm : Form
        {
            private readonly HdrDisplayInfo _display;
            private readonly D3DPresenter _presenter = new D3DPresenter();
            private uint[] _texels = Array.Empty<uint>();
            private int _step;

            public HdrCalibrationResult Values { get; }
            public bool Saved { get; private set; }
            public string? Error { get; private set; }

            public CalibrationForm(HdrDisplayInfo display, HdrCalibrationResult start)
            {
                _display = display;
                Values = start;
                Text = "AstroHybrid HDR calibration";
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                Bounds = Screen.PrimaryScreen.Bounds;
                BackColor = Color.Black;
                KeyPreview = true;
                ShowInTaskbar = true;
                SetStyle(ControlStyles.Opaque | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint, true);
            }

            protected override void OnShown(EventArgs e)
            {
                base.OnShown(e);
                try
                {
                    _presenter.Create(Handle, ClientSize.Width, ClientSize.Height);
                    Redraw();
                }
                catch (Exception ex)
                {
                    Error = ex.Message;
                    Close();
                }
            }

            protected override void OnPaintBackground(PaintEventArgs e) { }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (_presenter.Ready) Redraw();
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                base.OnKeyDown(e);
                var stepSize = e.Shift ? 100 : 10;
                switch (e.KeyCode)
                {
                    case Keys.Escape:
                        Close();
                        return;
                    case Keys.Right:
                    case Keys.Up:
                        Change(stepSize);
                        break;
                    case Keys.Left:
                    case Keys.Down:
                        Change(-stepSize);
                        break;
                    case Keys.Enter:
                    case Keys.Space:
                        if (_step == 2)
                        {
                            Saved = true;
                            Close();
                            return;
                        }
                        _step++;
                        break;
                    case Keys.Back:
                        if (_step > 0) _step--;
                        break;
                    default:
                        return;
                }
                e.Handled = true;
                Redraw();
            }

            private void Change(int delta)
            {
                switch (_step)
                {
                    case 0:
                        Values.Peak = Math.Max(HdrOptions.MinPeak, Math.Min(HdrOptions.MaxPeak, Values.Peak + delta));
                        Values.FullFrame = Math.Min(Values.FullFrame, Values.Peak);
                        break;
                    case 1:
                        Values.FullFrame = Math.Max(HdrOptions.MinFullFrame, Math.Min(Values.Peak, Values.FullFrame + delta));
                        break;
                    default:
                        Values.PaperWhite = Math.Max(HdrOptions.MinPaperWhite, Math.Min(Math.Min(HdrOptions.MaxPaperWhite, Values.Peak), Values.PaperWhite + delta));
                        break;
                }
            }

            private void Redraw()
            {
                try
                {
                    var width = _presenter.Width;
                    var height = _presenter.Height;
                    if (_texels.Length != width * height) _texels = new uint[width * height];
                    FillPattern(_texels, width, height, _step, Values);
                    DrawText(width, height);
                    _presenter.Present(_texels);
                }
                catch (Exception ex)
                {
                    Error = ex.Message;
                    Close();
                }
            }

            // Instructions in the band at the bottom, in greys at paper white (a 256-entry table: no per-pixel PQ).
            private void DrawText(int width, int height)
            {
                var band = TextBandHeight(height);
                var lines = Instructions();
                var lut = new uint[256];
                for (var i = 0; i < 256; i++)
                    lut[i] = i == 0 ? HdrOptions.PackPqGrey(0) : HdrOptions.PackPqGrey(Values.PaperWhite * Math.Pow(i / 255.0, 2.2));
                using var bitmap = new Bitmap(width, band, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                using (var g = Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.Black);
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    var size = Math.Max(14f, band / 9f);
                    using var title = new Font("Segoe UI Semibold", size * 1.25f, GraphicsUnit.Pixel);
                    using var body = new Font("Segoe UI", size, GraphicsUnit.Pixel);
                    var x = width / 20f;
                    var y = band / 10f;
                    g.DrawString(lines[0], title, Brushes.White, x, y);
                    y += title.GetHeight(g) * 1.15f;
                    for (var i = 1; i < lines.Length; i++)
                    {
                        g.DrawString(lines[i], body, i == lines.Length - 1 ? Brushes.Gray : Brushes.Gainsboro, x, y);
                        y += body.GetHeight(g) * 1.1f;
                    }
                }
                var data = bitmap.LockBits(new Rectangle(0, 0, width, band), System.Drawing.Imaging.ImageLockMode.ReadOnly,
                    System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                try
                {
                    var row = new int[width];
                    var top = height - band;
                    for (var y = 0; y < band; y++)
                    {
                        Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, width);
                        var offset = (top + y) * width;
                        for (var x = 0; x < width; x++) _texels[offset + x] = lut[(row[x] >> 8) & 0xFF];
                    }
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }
            }

            private string[] Instructions()
            {
                const string keys = "Left/Right: change (hold Shift for bigger steps)    Enter: next    Backspace: back    Esc: cancel";
                switch (_step)
                {
                    case 0:
                        return new[]
                        {
                            string.Format(CultureInfo.InvariantCulture, "HDR calibration 1/3 - peak brightness: {0} nits", Values.Peak),
                            "Raise the value until the symbol in the square just disappears, then press Enter.",
                            string.Format(CultureInfo.InvariantCulture, "Windows reports {0:0} nits for this display. {1}", _display.MaxLuminance, keys),
                        };
                    case 1:
                        return new[]
                        {
                            string.Format(CultureInfo.InvariantCulture, "HDR calibration 2/3 - full-screen brightness: {0} nits", Values.FullFrame),
                            "Raise the value until the symbol just disappears, then press Enter.",
                            string.Format(CultureInfo.InvariantCulture, "Windows reports {0:0} nits for this display. {1}", _display.MaxFullFrameLuminance, keys),
                        };
                    default:
                        return new[]
                        {
                            string.Format(CultureInfo.InvariantCulture, "HDR calibration 3/3 - menus and HUD (paper white): {0} nits", Values.PaperWhite),
                            "Choose how bright mid-tones, menus and the HUD look: 200 nits suits most rooms, 300 is the game's own. Enter saves.",
                            keys,
                        };
                }
            }

            protected override void Dispose(bool disposing)
            {
                _presenter.Dispose();
                base.Dispose(disposing);
            }
        }

        // A flip-model DXGI swapchain in R10G10B10A2 with the ST 2084 / BT.2020 colour space (HDR10), filled
        // from the CPU with UpdateSubresource: no shaders. COM calls go through the vtables (d3d11.h/dxgi1_4.h order).
        private sealed class D3DPresenter : IDisposable
        {
            private IntPtr _device, _context, _swapchain;

            public int Width { get; private set; }
            public int Height { get; private set; }
            public bool Ready => _swapchain != IntPtr.Zero;

            public void Create(IntPtr hwnd, int width, int height)
            {
                Width = Math.Max(1, width);
                Height = Math.Max(1, height);
                Check(D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0, IntPtr.Zero, 0, 7, out _device, out _, out _context), "D3D11CreateDevice");

                var dxgiDevice = Query(_device, new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c"));
                IntPtr adapter = IntPtr.Zero, factory = IntPtr.Zero, swapchain1 = IntPtr.Zero;
                try
                {
                    Check(Call<GetAdapterFn>(dxgiDevice, 7)(dxgiDevice, out adapter), "IDXGIDevice::GetAdapter");
                    var factoryId = new Guid("50c83a1c-e072-4c48-87b0-3630fa36a6d0");
                    Check(Call<GetParentFn>(adapter, 6)(adapter, ref factoryId, out factory), "IDXGIAdapter::GetParent");
                    var desc = new SwapChainDesc1
                    {
                        Width = (uint)Width,
                        Height = (uint)Height,
                        Format = 24, // DXGI_FORMAT_R10G10B10A2_UNORM
                        SampleCount = 1,
                        BufferUsage = 0x20, // DXGI_USAGE_RENDER_TARGET_OUTPUT
                        BufferCount = 2,
                        SwapEffect = 4, // DXGI_SWAP_EFFECT_FLIP_DISCARD
                    };
                    Check(Call<CreateSwapChainForHwndFn>(factory, 15)(factory, _device, hwnd, ref desc, IntPtr.Zero, IntPtr.Zero, out swapchain1),
                        "IDXGIFactory2::CreateSwapChainForHwnd");
                    _swapchain = Query(swapchain1, new Guid("94d99bdb-f1f8-4ab0-b236-7da0170edab1"));
                    const uint hdr10 = 12; // DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020
                    Check(Call<CheckColorSpaceFn>(_swapchain, 37)(_swapchain, hdr10, out var support), "CheckColorSpaceSupport");
                    if ((support & 1) == 0) throw new InvalidOperationException("The display does not accept HDR10 output (is Windows HDR on?).");
                    Check(Call<SetColorSpaceFn>(_swapchain, 38)(_swapchain, hdr10), "SetColorSpace1");
                }
                finally
                {
                    Release(swapchain1);
                    Release(factory);
                    Release(adapter);
                    Release(dxgiDevice);
                }
            }

            public void Present(uint[] texels)
            {
                var textureId = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
                Check(Call<GetBufferFn>(_swapchain, 9)(_swapchain, 0, ref textureId, out var buffer), "IDXGISwapChain::GetBuffer");
                var pin = GCHandle.Alloc(texels, GCHandleType.Pinned);
                try
                {
                    Call<UpdateSubresourceFn>(_context, 48)(_context, buffer, 0, IntPtr.Zero, pin.AddrOfPinnedObject(), (uint)(Width * 4), 0);
                }
                finally
                {
                    pin.Free();
                    Release(buffer);
                }
                Check(Call<PresentFn>(_swapchain, 8)(_swapchain, 1, 0), "IDXGISwapChain::Present");
            }

            public void Dispose()
            {
                Release(_swapchain);
                Release(_context);
                Release(_device);
                _swapchain = _context = _device = IntPtr.Zero;
            }

            private static void Check(int hr, string what)
            {
                if (hr < 0) throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, "{0} failed (0x{1:X8}).", what, hr));
            }

            private static IntPtr Query(IntPtr unknown, Guid iid)
            {
                Check(Marshal.QueryInterface(unknown, ref iid, out var result), "QueryInterface " + iid);
                return result;
            }

            private static void Release(IntPtr unknown)
            {
                if (unknown != IntPtr.Zero) Marshal.Release(unknown);
            }

            private static T Call<T>(IntPtr instance, int slot) where T : Delegate =>
                (T)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size), typeof(T));

            [StructLayout(LayoutKind.Sequential)]
            private struct SwapChainDesc1
            {
                public uint Width, Height, Format, Stereo, SampleCount, SampleQuality, BufferUsage, BufferCount, Scaling, SwapEffect, AlphaMode, Flags;
            }

            [DllImport("d3d11.dll")]
            private static extern int D3D11CreateDevice(IntPtr adapter, int driverType, IntPtr software, uint flags, IntPtr featureLevels,
                uint featureLevelCount, uint sdkVersion, out IntPtr device, out int featureLevel, out IntPtr context);

            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetAdapterFn(IntPtr self, out IntPtr adapter);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetParentFn(IntPtr self, ref Guid riid, out IntPtr parent);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate int CreateSwapChainForHwndFn(IntPtr self, IntPtr device, IntPtr hwnd, ref SwapChainDesc1 desc, IntPtr fullscreen, IntPtr output, out IntPtr swapchain);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int CheckColorSpaceFn(IntPtr self, uint colorSpace, out uint support);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int SetColorSpaceFn(IntPtr self, uint colorSpace);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetBufferFn(IntPtr self, uint index, ref Guid riid, out IntPtr surface);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)]
            private delegate void UpdateSubresourceFn(IntPtr self, IntPtr resource, uint subresource, IntPtr box, IntPtr data, uint rowPitch, uint depthPitch);
            [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int PresentFn(IntPtr self, uint syncInterval, uint flags);
        }
    }
}
