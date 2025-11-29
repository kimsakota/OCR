using System;
using System.Collections.Generic; // Để dùng List
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks; // Để dùng Task.Delay (Async)
using System.Windows;
using System.Windows.Threading;
using Tesseract;

namespace WpfApp2
{
    // Class đại diện cho một bước hành động
    public class ClickStep
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int DelayMs { get; set; }

        public override string ToString()
        {
            return $"👉 Click ({X}, {Y}) -> Chờ {DelayMs} ms";
        }
    }

    public partial class MainWindow : Window
    {
        private DispatcherTimer _ocrTimer;
        private DispatcherTimer _mouseTimer;

        private bool _isRunning = false;
        private bool _isProcessing = false; // Cờ để chặn timer khi đang chạy kịch bản click
        private TesseractEngine? _ocrEngine;

        // Danh sách các bước click
        private List<ClickStep> _scriptSteps = new List<ClickStep>();

        // --- API CHUỘT ---
        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        [DllImport("user32.dll")]
        static extern bool SetCursorPos(int x, int y); //Dịch chuyển con trỏ chuột tới (x, y) ngay lập tức

        [DllImport("user32.dll")]
        public static extern void mouse_event(int dwFlags, int dx, int dy, int cButtons, int dwExtraInfo);
        //dwFlags: Hành động là gì? (Nhấn xuống, nhả ra, di chuyển...)
        //dx, dy: Tọa độ (thường để là 0 nếu đã dùng SetCursorPos trước đó).
        //cButtons, dwExtraInfo: Thường để là 0 (dùng cho chuột giữa hoặc các chức năng nâng cao).

        private const int MOUSEEVENTF_LEFTDOWN = 0x02;
        private const int MOUSEEVENTF_LEFTUP = 0x04;

        public MainWindow()
        {
            InitializeComponent();

            _ocrTimer = new DispatcherTimer();
            _ocrTimer.Interval = TimeSpan.FromSeconds(1);
            _ocrTimer.Tick += OcrTimer_Tick;

            _mouseTimer = new DispatcherTimer();
            _mouseTimer.Interval = TimeSpan.FromMilliseconds(100);
            _mouseTimer.Tick += MouseTimer_Tick;
            _mouseTimer.Start();

            this.Loaded += (s, e) => InitializeOcr();
        }

        // --- XỬ LÝ SỰ KIỆN GIAO DIỆN ---
        private void BtnAddStep_Click(object sender, RoutedEventArgs e)
        {
            if (int.TryParse(txtActionX.Text, out int x) &&
                int.TryParse(txtActionY.Text, out int y) &&
                int.TryParse(txtActionDelay.Text, out int delay))
            {
                // Xử lý đơn vị thời gian
                if (cbUnit.SelectedIndex == 1) // Nếu chọn 's'
                {
                    delay *= 1000;
                }

                var step = new ClickStep { X = x, Y = y, DelayMs = delay };
                _scriptSteps.Add(step);
                lstActions.Items.Add(step); // Hiển thị lên ListBox
                Log($"Đã thêm bước: {step}");
            }
            else
            {
                MessageBox.Show("Vui lòng nhập số hợp lệ cho tọa độ và thời gian!");
            }
        }

        private void BtnClearSteps_Click(object sender, RoutedEventArgs e)
        {
            _scriptSteps.Clear();
            lstActions.Items.Clear();
            Log("Đã xóa danh sách hành động.");
        }

        // --- LOGIC CHÍNH ---
        private void MouseTimer_Tick(object? sender, EventArgs e)
        {
            POINT p;
            if (GetCursorPos(out p))
            {
                lblMousePos.Text = $"Tọa độ chuột: X={p.X}, Y={p.Y}";
            }
        }

        private void InitializeOcr()
        {
            try
            {
                string baseDir = AppDomain.CurrentDomain.BaseDirectory;
                string tessDataPath = Path.Combine(baseDir, "tessdata");
                string lang = "vie";
                string trainedDataPath = Path.Combine(tessDataPath, $"{lang}.traineddata");

                if (!Directory.Exists(tessDataPath) || !File.Exists(trainedDataPath))
                {
                    Log($"[LỖI] Thiếu data OCR tại: {tessDataPath}");
                    return;
                }

                _ocrEngine = new TesseractEngine(tessDataPath, lang, EngineMode.Default);
                Log($"Khởi tạo OCR ({lang}) thành công!");
            }
            catch (Exception ex)
            {
                Log($"Lỗi OCR: {ex.Message}");
            }
        }

        private void BtnTest_Click(object sender, RoutedEventArgs e)
        {
            // Gọi hàm async nhưng không cần await ở đây vì là button click
            _ = ProcessScreenAsync(false);
        }

        private void BtnToggle_Click(object sender, RoutedEventArgs e)
        {
            if (!_isRunning)
            {
                _isRunning = true;
                btnToggle.Content = "DỪNG AUTO";
                btnToggle.Background = System.Windows.Media.Brushes.LightGreen;
                _ocrTimer.Start();
                Log("Đã bắt đầu theo dõi...");
            }
            else
            {
                StopAuto();
            }
        }

        private void StopAuto()
        {
            _isRunning = false;
            _ocrTimer.Stop();
            btnToggle.Content = "BẮT ĐẦU AUTO";
            btnToggle.Background = System.Windows.Media.Brushes.LightGray;
            Log("Đã dừng.");
        }

        // Chuyển sang async void để dùng await bên trong
        private async void OcrTimer_Tick(object? sender, EventArgs e)
        {
            // Nếu đang bận xử lý chuỗi click thì bỏ qua lần tick này
            if (_isProcessing) return;

            _isProcessing = true;
            await ProcessScreenAsync(true);
            _isProcessing = false;
        }

        private async Task ProcessScreenAsync(bool autoClick)
        {
            if (_ocrEngine == null)
            {
                if (!autoClick) Log("OCR chưa sẵn sàng.");
                return;
            }

            try
            {
                if (!int.TryParse(txtX1.Text, out int x1)) x1 = 0;
                if (!int.TryParse(txtY1.Text, out int y1)) y1 = 0;
                if (!int.TryParse(txtX2.Text, out int x2)) x2 = 100;
                if (!int.TryParse(txtY2.Text, out int y2)) y2 = 100;

                int x = Math.Min(x1, x2);
                int y = Math.Min(y1, y2);
                int w = Math.Abs(x2 - x1);
                int h = Math.Abs(y2 - y1);

                if (w < 5 || h < 5) return;

                using (Bitmap bmp = new Bitmap(w, h))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.CopyFromScreen(x, y, 0, 0, bmp.Size);
                    }

                    using (MemoryStream stream = new MemoryStream())
                    {
                        bmp.Save(stream, System.Drawing.Imaging.ImageFormat.Bmp);

                        using (var pix = Pix.LoadFromMemory(stream.ToArray()))
                        {
                            using (var page = _ocrEngine.Process(pix))
                            {
                                string text = page.GetText().Trim();

                                if (!string.IsNullOrEmpty(text))
                                {
                                    Log($"Đọc: '{text}' ({page.GetMeanConfidence():P0})");

                                    string keyword = txtKeyword.Text.Trim();
                                    bool isMatch = false;

                                    if (chkExactMatch.IsChecked == true)
                                        isMatch = text.Equals(keyword, StringComparison.OrdinalIgnoreCase);
                                    else
                                        isMatch = text.IndexOf(keyword, StringComparison.OrdinalIgnoreCase) >= 0;

                                    if (isMatch)
                                    {
                                        lblStatus.Text = "Trạng thái: TÌM THẤY!";
                                        if (autoClick)
                                        {
                                            await ExecuteClickSequence(x + w / 2, y + h / 2);
                                            StopAuto();
                                        }
                                    }
                                }
                                else if (!autoClick) Log("Không có chữ.");
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log($"Lỗi: {ex.Message}");
                StopAuto();
            }
        }

        // Hàm thực thi chuỗi hành động
        private async Task ExecuteClickSequence(int ocrX, int ocrY)
        {
            // Kiểm tra xem user chọn chế độ nào
            if (rbClickOCR.IsChecked == true)
            {
                // Mode 1: Click vào chỗ tìm thấy
                Log($"--> Click vào vị trí chữ tìm thấy ({ocrX}, {ocrY})");
                PerformClick(ocrX, ocrY);
            }
            else
            {
                // Mode 2: Chạy danh sách kịch bản
                if (_scriptSteps.Count == 0)
                {
                    Log("Danh sách kịch bản trống!");
                    return;
                }

                Log("--> Bắt đầu chạy kịch bản click...");
                foreach (var step in _scriptSteps)
                {
                    Log($"Executing: {step}");

                    // Gọi trực tiếp PerformClick
                    PerformClick(step.X, step.Y);

                    // Chờ (Delay) theo cấu hình người dùng
                    if (step.DelayMs > 0)
                    {
                        await Task.Delay(step.DelayMs);
                    }
                }
                Log("--> Đã xong kịch bản.");
            }
        }

        private void PerformClick(int x, int y)
        {
            // Di chuyển chuột
            SetCursorPos(x, y);

            // Click ngay lập tức (dùng 0,0 để click tại chỗ con trỏ đang đứng)
            mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, 0);
            mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, 0);
        }

        private void Log(string msg)
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                txtLog.AppendText($"[{DateTime.Now:mm:ss}] {msg}\n");
                txtLog.ScrollToEnd();
            });
        }

        protected override void OnClosed(EventArgs e)
        {
            _ocrEngine?.Dispose();
            _mouseTimer.Stop();
            base.OnClosed(e);
        }
    }
}