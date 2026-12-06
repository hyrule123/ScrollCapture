using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;
using System.Threading.Tasks;

namespace ScrollCapture
{
    internal sealed class CaptureOptions
    {
        public bool ManualScroll;
        public int WheelNotches = 3;
        public int DelayMs = 300;
        public int MaxHeight = 30000;
        /// <summary>자동 스크롤: 마우스를 영역 밖으로 옮긴 뒤 캡처까지 기다리는 시간 (hover 애니메이션 대기).</summary>
        public int HoverSettleMs = 200;
        /// <summary>진단용: 각 프레임을 PNG 로 저장하고 이어 붙이기 결과를 log.txt 에 기록.</summary>
        public bool DebugSaveFrames;
        /// <summary>이어 붙이기 허용 오차 (픽셀 R/G/B 차이, 0 = 정확히 같은 행만).</summary>
        public int MatchTolerance = 12;
    }

    /// <summary>
    /// 디버그 프레임 저장: exe 옆 ScrollCapture_Debug\yyyyMMdd_HHmmss\ 에 frame_000.png ... 와 log.txt.
    /// 폴더를 만들 수 없으면 조용히 비활성화됩니다 (캡처에는 영향 없음).
    /// </summary>
    internal sealed class FrameDebugLog
    {
        private readonly string _dir;
        private readonly StringBuilder _log = new StringBuilder();
        private int _index;

        private FrameDebugLog(string dir) { _dir = dir; }

        public string Directory { get { return _dir; } }

        public static FrameDebugLog TryCreate(Rectangle region, CaptureOptions o)
        {
            try
            {
                string root = Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "ScrollCapture_Debug");
                string dir = Path.Combine(root, DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture));
                System.IO.Directory.CreateDirectory(dir);
                var d = new FrameDebugLog(dir);
                var mon = Screen.FromRectangle(region);
                d.Line(string.Format(CultureInfo.InvariantCulture,
                    "region={0},{1} {2}x{3}  monitor={4} {5}x{6}",
                    region.X, region.Y, region.Width, region.Height, mon.DeviceName, mon.Bounds.Width, mon.Bounds.Height));
                d.Line(string.Format(CultureInfo.InvariantCulture,
                    "mode={0} wheelNotches={1} delayMs={2} hoverSettleMs={3} maxHeight={4} matchTolerance={5}",
                    o.ManualScroll ? "Manual" : "Auto", o.WheelNotches, o.DelayMs, o.HoverSettleMs, o.MaxHeight, o.MatchTolerance));
                d.Flush();
                return d;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>프레임을 저장하고 저장한 파일 이름을 반환합니다. (Bitmap 은 Dispose 하지 않음)</summary>
        public string SaveFrame(Bitmap frame)
        {
            string name = string.Format(CultureInfo.InvariantCulture, "frame_{0:000}.png", _index++);
            try { frame.Save(Path.Combine(_dir, name), ImageFormat.Png); }
            catch (Exception ex) { Line(name + " 저장 실패: " + ex.Message); }
            return name;
        }

        public void Line(string text)
        {
            _log.AppendLine(text);
        }

        public void Flush()
        {
            try { File.WriteAllText(Path.Combine(_dir, "log.txt"), _log.ToString(), new UTF8Encoding(false)); }
            catch (Exception) { }
        }
    }

    internal sealed class CaptureResult
    {
        public Bitmap Image;
        public int Frames;
        public int NoMatchCount;
        public bool HitMaxHeight;
        /// <summary>디버그 프레임을 저장한 폴더 (저장하지 않았으면 null).</summary>
        public string DebugDirectory;
    }

    /// <summary>선택된 영역을 반복 캡처하면서 스크롤하고, 프레임을 이어 붙입니다.</summary>
    /// <remarks>
    /// 자동 스크롤 한 번의 순서:
    ///  커서를 영역 가운데로 → 휠 → DelayMs 대기 (커서는 그 자리에서 스크롤이 끝날 때까지 유지)
    ///  → 커서를 영역 밖으로 → HoverSettleMs 대기 (hover 효과 해제) → 캡처
    /// </remarks>
    internal sealed class CaptureSession
    {
        private readonly Rectangle _region;
        private readonly CaptureOptions _options;
        private volatile bool _stopRequested;

        public CaptureSession(Rectangle region, CaptureOptions options)
        {
            _region = region;
            _options = options;
        }

        /// <summary>
        /// 캡처 중 커서를 둘 위치: 진행 상태 창 가운데(영역 밖에 배치됨),
        /// 그게 영역과 겹치면 영역 바로 바깥의 화면 안 지점.
        /// </summary>
        private Point FindParkingPoint(Form status)
        {
            var region = Rectangle.Inflate(_region, 4, 4); // 테두리 바깥
            var statusCenter = new Point(status.Left + status.Width / 2, status.Top + status.Height / 2);
            if (!region.Contains(statusCenter)) return statusCenter;

            const int gap = 20;
            var cy = _region.Top + _region.Height / 2;
            var cx = _region.Left + _region.Width / 2;
            var candidates = new[]
            {
                new Point(region.Right + gap, cy),
                new Point(region.Left - gap, cy),
                new Point(cx, region.Bottom + gap),
                new Point(cx, region.Top - gap),
            };
            foreach (var p in candidates)
                foreach (var screen in Screen.AllScreens)
                    if (screen.Bounds.Contains(p)) return p;

            // 영역이 화면 전체를 덮는 경우: 영역 가장자리 (가운데보다는 hover 가 덜 생김)
            var mon = Screen.FromRectangle(_region).Bounds;
            return new Point(mon.Right - 1, mon.Bottom - 1);
        }

        /// <summary>영역을 캡처해 이어 붙입니다. 디버그 모드면 프레임 저장과 결과 기록도 함께.</summary>
        private AddResult CaptureAndAdd(Stitcher stitcher, FrameDebugLog debug)
        {
            var bmp = ScreenCapture.Capture(_region);
            if (debug == null) return stitcher.Add(bmp);

            string name = debug.SaveFrame(bmp);
            var result = stitcher.Add(bmp); // bmp 는 여기서 Dispose 됨
            debug.Line(string.Format(CultureInfo.InvariantCulture, "{0,-14}{1,-10}{2}  height={3}",
                name, result, stitcher.LastInfo, stitcher.CurrentHeight));
            debug.Flush();
            return result;
        }

        public async Task<CaptureResult> RunAsync()
        {
            var stitcher = new Stitcher(_region.Width, _region.Height) { MatchTolerance = _options.MatchTolerance };
            var border = new RegionBorderForm(_region, 3, Color.FromArgb(255, 0, 0));
            var status = new CaptureStatusForm(_options.ManualScroll);
            status.StopRequested += (s, e) => _stopRequested = true;

            NativeMethods.POINT savedCursor;
            bool cursorSaved = NativeMethods.GetCursorPos(out savedCursor);

            int noMatch = 0;
            bool hitMax = false;
            var debug = _options.DebugSaveFrames ? FrameDebugLog.TryCreate(_region, _options) : null;

            try
            {
                border.Show();
                status.PlaceOutside(_region);
                status.Show();
                status.SetStatus(_options.ManualScroll ? "스크롤하면 자동으로 이어 붙입니다" : "캡처 시작...");

                await Task.Delay(120); // 오버레이가 사라지고 화면이 갱신될 시간

                Point parking = FindParkingPoint(status);

                if (!_options.ManualScroll)
                {
                    // 영역 선택 직후 커서가 영역 안에 있을 수 있으므로 첫 캡처 전에도 치움
                    NativeMethods.SetCursorPos(parking.X, parking.Y);
                    await Task.Delay(_options.HoverSettleMs);
                }

                await Task.Run(() => CaptureAndAdd(stitcher, debug));

                var center = new Point(_region.Left + _region.Width / 2, _region.Top + _region.Height / 2);
                int identicalStreak = 0;

                while (!_stopRequested)
                {
                    if (stitcher.CurrentHeight >= _options.MaxHeight)
                    {
                        hitMax = true;
                        break;
                    }

                    if (!_options.ManualScroll)
                    {
                        // 휠은 커서 아래 창으로 가므로 영역 가운데에서 보내고, 스크롤이 끝날 때까지 커서를 그대로 둠
                        // (일찍 치우면 일부 프로그램은 스크롤을 처리하지 않음)
                        NativeMethods.SetCursorPos(center.X, center.Y);
                        NativeMethods.SendMouseWheel(-NativeMethods.WHEEL_DELTA * _options.WheelNotches);
                        await Task.Delay(_options.DelayMs);

                        // hover 효과가 찍히지 않도록 커서를 영역 밖으로 치우고 hover 가 풀릴 때까지 대기
                        NativeMethods.SetCursorPos(parking.X, parking.Y);
                        await Task.Delay(_options.HoverSettleMs);
                    }
                    else
                    {
                        await Task.Delay(_options.DelayMs);
                    }
                    if (_stopRequested) break;

                    var result = await Task.Run(() => CaptureAndAdd(stitcher, debug));

                    if (result == AddResult.Identical)
                    {
                        identicalStreak++;
                        // 자동 모드에서는 더 이상 화면이 바뀌지 않으면 끝까지 스크롤된 것으로 판단
                        if (!_options.ManualScroll && identicalStreak >= 2) break;
                    }
                    else
                    {
                        identicalStreak = 0;
                        if (result == AddResult.NoMatch) noMatch++;
                    }

                    status.SetStatus(string.Format("프레임 {0}개 · 높이 {1:N0}px{2}",
                        stitcher.FrameCount, stitcher.CurrentHeight,
                        noMatch > 0 ? string.Format(" · 불일치 {0}", noMatch) : ""));
                }

                if (debug != null)
                {
                    debug.Line(string.Format(CultureInfo.InvariantCulture, "end: frames={0} noMatch={1} hitMax={2} stopped={3}",
                        stitcher.FrameCount, noMatch, hitMax, _stopRequested));
                    debug.Flush();
                }

                var image = await Task.Run(() => stitcher.Finish());
                return new CaptureResult
                {
                    Image = image,
                    Frames = stitcher.FrameCount,
                    NoMatchCount = noMatch,
                    HitMaxHeight = hitMax,
                    DebugDirectory = debug != null ? debug.Directory : null,
                };
            }
            finally
            {
                status.Close();
                status.Dispose();
                border.Close();
                border.Dispose();
                if (cursorSaved && !_options.ManualScroll)
                    NativeMethods.SetCursorPos(savedCursor.X, savedCursor.Y);
            }
        }
    }
}
