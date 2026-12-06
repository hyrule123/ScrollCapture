using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace ScrollCapture
{
    /// <summary>
    /// 실행 파일과 같은 폴더의 ScrollCapture.ini 에 저장되는 설정.
    /// 파일이 없거나 값이 잘못되어 있으면 기본값을 사용합니다.
    /// </summary>
    internal sealed class AppSettings
    {
        public static AppSettings Current { get; private set; } = new AppSettings();

        public static string FilePath
        {
            get { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "ScrollCapture.ini"); }
        }

        // [Capture]
        public bool ManualScroll;
        public int WheelNotches = 3;
        public int AutoDelayMs = 300;
        public int ManualIntervalMs = 100;
        public int MaxHeight = 30000;
        public int HoverSettleMs = 200;
        public bool DebugSaveFrames; // ini 에서만 설정
        public int MatchTolerance = 12; // ini 에서만 설정

        // [MainWindow]
        public Point? MainLocation;

        // [Save]
        public string LastDirectory = "";
        public int SaveFormatIndex = 1; // 1=PNG, 2=JPEG, 3=BMP (SaveFileDialog.FilterIndex)
        public int JpegQuality = 92;

        /// <summary>마지막 저장 실패 메시지 (성공 시 null).</summary>
        public string LastError { get; private set; }

        public static void Load()
        {
            var s = new AppSettings();
            try
            {
                if (File.Exists(FilePath))
                    s.Apply(Parse(File.ReadAllLines(FilePath, Encoding.UTF8)));
            }
            catch (Exception)
            {
                // 읽을 수 없으면 기본값으로 시작
            }
            Current = s;
        }

        /// <summary>
        /// ini 에서만 바꿀 수 있는 값(화면에 입력란이 없는 값: JpegQuality, DebugSaveFrames, MatchTolerance)을 파일에서 다시 읽습니다.
        /// 프로그램 실행 중에 ini 를 고쳐도 반영되고, 저장할 때 이전 값으로 덮어쓰지 않도록 함.
        /// </summary>
        public void ReloadFileOnlyValues()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                var fresh = new AppSettings();
                fresh.Apply(Parse(File.ReadAllLines(FilePath, Encoding.UTF8)));
                JpegQuality = fresh.JpegQuality;
                DebugSaveFrames = fresh.DebugSaveFrames;
                MatchTolerance = fresh.MatchTolerance;
            }
            catch (Exception)
            {
                // 읽을 수 없으면 현재 값 유지
            }
        }

        public bool Save()
        {
            try
            {
                string path = FilePath;
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, Serialize(), new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(tmp, path, null);
                else File.Move(tmp, path);
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                // Program Files 처럼 쓰기 권한이 없는 폴더 등
                LastError = ex.Message;
                try { File.Delete(FilePath + ".tmp"); } catch { }
                return false;
            }
        }

        private string Serialize()
        {
            var sb = new StringBuilder();
            sb.AppendLine("; ScrollCapture 설정 파일 (프로그램 종료 시 자동 저장)");
            sb.AppendLine();
            sb.AppendLine("[Capture]");
            sb.AppendLine("; Auto = 자동 스크롤, Manual = 직접 스크롤");
            sb.AppendLine("Mode=" + (ManualScroll ? "Manual" : "Auto"));
            sb.AppendLine("WheelNotches=" + I(WheelNotches));
            sb.AppendLine("AutoDelayMs=" + I(AutoDelayMs));
            sb.AppendLine("ManualIntervalMs=" + I(ManualIntervalMs));
            sb.AppendLine("MaxHeight=" + I(MaxHeight));
            sb.AppendLine("; 자동 스크롤: 커서를 캡처 영역 밖으로 치운 뒤 캡처까지 대기 시간(ms). hover 효과가 사라질 때까지 기다림");
            sb.AppendLine("HoverSettleMs=" + I(HoverSettleMs));
            sb.AppendLine("; 이어 붙일 때 겹침을 정확히 찾지 못하면, 픽셀 색 차이가 이 값(0~64) 이하인 줄을 같은 줄로 보고 다시 찾음. 0 = 사용 안 함");
            sb.AppendLine("MatchTolerance=" + I(MatchTolerance));
            sb.AppendLine("; 1 = 캡처한 프레임을 exe 옆 ScrollCapture_Debug 폴더에 PNG 로 저장 (이어 붙이기 문제 진단용)");
            sb.AppendLine("DebugSaveFrames=" + (DebugSaveFrames ? "1" : "0"));
            sb.AppendLine();
            sb.AppendLine("[MainWindow]");
            sb.AppendLine("X=" + (MainLocation.HasValue ? I(MainLocation.Value.X) : ""));
            sb.AppendLine("Y=" + (MainLocation.HasValue ? I(MainLocation.Value.Y) : ""));
            sb.AppendLine();
            sb.AppendLine("[Save]");
            sb.AppendLine("LastDirectory=" + (LastDirectory ?? ""));
            sb.AppendLine("; PNG, JPEG, BMP");
            sb.AppendLine("Format=" + (SaveFormatIndex == 2 ? "JPEG" : SaveFormatIndex == 3 ? "BMP" : "PNG"));
            sb.AppendLine("JpegQuality=" + I(JpegQuality));
            return sb.ToString();
        }

        private void Apply(Dictionary<string, string> v)
        {
            string s;
            if (v.TryGetValue("capture.mode", out s))
                ManualScroll = s.Trim().Equals("Manual", StringComparison.OrdinalIgnoreCase);
            WheelNotches = GetInt(v, "capture.wheelnotches", 1, 30, WheelNotches);
            AutoDelayMs = GetInt(v, "capture.autodelayms", 30, 5000, AutoDelayMs);
            ManualIntervalMs = GetInt(v, "capture.manualintervalms", 30, 5000, ManualIntervalMs);
            MaxHeight = GetInt(v, "capture.maxheight", 500, 200000, MaxHeight);
            HoverSettleMs = GetInt(v, "capture.hoversettlems", 0, 5000, HoverSettleMs);
            MatchTolerance = GetInt(v, "capture.matchtolerance", 0, 64, MatchTolerance);
            DebugSaveFrames = GetInt(v, "capture.debugsaveframes", 0, 1, 0) == 1;

            int x, y;
            if (TryInt(v, "mainwindow.x", out x) && TryInt(v, "mainwindow.y", out y))
                MainLocation = new Point(x, y);

            if (v.TryGetValue("save.lastdirectory", out s)) LastDirectory = s.Trim();
            if (v.TryGetValue("save.format", out s))
            {
                s = s.Trim().ToUpperInvariant();
                SaveFormatIndex = (s == "JPEG" || s == "JPG") ? 2 : s == "BMP" ? 3 : 1;
            }
            JpegQuality = GetInt(v, "save.jpegquality", 1, 100, JpegQuality);
        }

        /// <summary>"섹션.키"(소문자) → 값 사전으로 읽습니다.</summary>
        private static Dictionary<string, string> Parse(string[] lines)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string section = "";
            foreach (var raw in lines)
            {
                string line = raw.Trim();
                if (line.Length == 0 || line[0] == ';' || line[0] == '#') continue;
                if (line[0] == '[' && line[line.Length - 1] == ']')
                {
                    section = line.Substring(1, line.Length - 2).Trim().ToLowerInvariant();
                    continue;
                }
                int eq = line.IndexOf('=');
                if (eq <= 0) continue;
                string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                result[section + "." + key] = line.Substring(eq + 1).Trim();
            }
            return result;
        }

        private static string I(int value) { return value.ToString(CultureInfo.InvariantCulture); }

        private static bool TryInt(Dictionary<string, string> v, string key, out int value)
        {
            string s;
            value = 0;
            return v.TryGetValue(key, out s) &&
                   int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        private static int GetInt(Dictionary<string, string> v, string key, int min, int max, int fallback)
        {
            int value;
            if (!TryInt(v, key, out value)) return fallback;
            return Math.Max(min, Math.Min(max, value));
        }
    }
}
