using System;
using System.Diagnostics;
using System.Drawing;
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
        public int HoverSettleMs = 100;
    }

    internal sealed class CaptureResult
    {
        public Bitmap Image;
        public int Frames;
        public int NoMatchCount;
        public bool HitMaxHeight;
    }

    /// <summary>선택된 영역을 반복 캡처하면서 스크롤하고, 프레임을 이어 붙입니다.</summary>
    /// <remarks>
    /// 자동 스크롤 한 번의 순서:
    ///  커서를 영역 가운데로 → 휠 → 30ms → 커서를 영역 밖으로 → HoverSettleMs 대기
    ///  → (휠부터 DelayMs 가 안 지났으면 나머지 대기) → 캡처
    /// </remarks>
    internal sealed class CaptureSession
    {
        private readonly Rectangle _region;
        private readonly CaptureOptions _options;
        private volatile bool _stopRequested;

        // 휠 입력이 커서 아래 창으로 전달될 때까지 기다린 뒤 커서를 치움
        private const int WheelDeliveryMs = 30;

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

        public async Task<CaptureResult> RunAsync()
        {
            var stitcher = new Stitcher(_region.Width, _region.Height);
            var border = new RegionBorderForm(_region, 3, Color.FromArgb(255, 0, 0));
            var status = new CaptureStatusForm(_options.ManualScroll);
            status.StopRequested += (s, e) => _stopRequested = true;

            NativeMethods.POINT savedCursor;
            bool cursorSaved = NativeMethods.GetCursorPos(out savedCursor);

            int noMatch = 0;
            bool hitMax = false;

            try
            {
                border.Show();
                status.PlaceOutside(_region);
                status.Show();
                status.SetStatus(_options.ManualScroll ? "스크롤하면 자동으로 이어 붙입니다" : "캡처 시작...");

                await Task.Delay(120); // 오버레이가 사라지고 화면이 갱신될 시간

                var region = _region;
                Point parking = FindParkingPoint(status);

                if (!_options.ManualScroll)
                {
                    // 영역 선택 직후 커서가 영역 안에 있을 수 있으므로 첫 캡처 전에도 치움
                    NativeMethods.SetCursorPos(parking.X, parking.Y);
                    await Task.Delay(_options.HoverSettleMs);
                }

                await Task.Run(() => stitcher.Add(ScreenCapture.Capture(region)));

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
                        // 휠은 커서 아래 창으로 가므로 영역 가운데에서 보낸 뒤,
                        // hover 효과가 찍히지 않도록 커서를 영역 밖으로 치우고 hover 가 풀릴 때까지 대기
                        var sinceWheel = Stopwatch.StartNew();
                        NativeMethods.SetCursorPos(center.X, center.Y);
                        NativeMethods.SendMouseWheel(-NativeMethods.WHEEL_DELTA * _options.WheelNotches);
                        await Task.Delay(WheelDeliveryMs);
                        NativeMethods.SetCursorPos(parking.X, parking.Y);
                        await Task.Delay(_options.HoverSettleMs);

                        // 스크롤 대기 시간(휠 기준)이 아직 남았으면 마저 대기
                        int remaining = _options.DelayMs - (int)sinceWheel.ElapsedMilliseconds;
                        if (remaining > 0) await Task.Delay(remaining);
                    }
                    else
                    {
                        await Task.Delay(_options.DelayMs);
                    }
                    if (_stopRequested) break;

                    var result = await Task.Run(() => stitcher.Add(ScreenCapture.Capture(region)));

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

                var image = await Task.Run(() => stitcher.Finish());
                return new CaptureResult
                {
                    Image = image,
                    Frames = stitcher.FrameCount,
                    NoMatchCount = noMatch,
                    HitMaxHeight = hitMax,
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
