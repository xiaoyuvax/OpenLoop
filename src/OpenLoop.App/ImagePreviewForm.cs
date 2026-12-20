using ChatFlow;

namespace OpenLoop.App
{
    /// <summary>
    /// 正文图片行的预览窗（无标题栏、黑底、置顶）：滚轮/上下键缩放，左右键只在本行图片间浏览，
    /// ESC 或失焦关闭。位置紧邻被点的缩略图，不覆盖它。
    /// </summary>
    internal sealed partial class ImagePreviewForm : Form
    {
        private IReadOnlyList<string> _paths = [];
        private int _index;
        private Image _image;
        private float _scale = 1f;
        private bool _dragging, _panning;
        private Point _dragStartScreen, _dragStartForm, _panStartPicture;

        public ImagePreviewForm()
        {
            InitializeComponent();
        }

        /// <summary>显示图片行里的某一张；再点同一行的其它图就换图，窗口位置保持。</summary>
        public void ShowRow(ChatImagePreviewEventArgs e)
        {
            if (e?.Paths == null || e.Paths.Count == 0) return;
            _paths = e.Paths;
            _index = Math.Clamp(e.Index, 0, _paths.Count - 1);
            ShowCurrent(e.CellScreenBounds, keepCenter: false);
        }

        private void ShowCurrent(Rectangle anchor, bool keepCenter)
        {
            LoadImage(_paths[_index]);
            if (_image == null)
            {
                Hide();
                return;
            }
            _scale = 1f;
            Rectangle work = anchor.IsEmpty ? Screen.FromControl(this).WorkingArea : Screen.FromRectangle(anchor).WorkingArea;
            Size size = Cap(FitSize(_image.Size, work), new Size(Math.Min(work.Width, 640), Math.Min(work.Height, 640)));
            Point center = new(Location.X + ClientSize.Width / 2, Location.Y + ClientSize.Height / 2);
            ClientSize = size;
            Location = keepCenter
                ? Clamp(new Point(center.X - size.Width / 2, center.Y - size.Height / 2), size, work)
                : Place(anchor, size, work);
            LayoutPicture(size);
            if (!Visible) Show();
            Focus();
            BringToFront();
        }

        private void LoadImage(string path)
        {
            Image loaded = null;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var source = Image.FromStream(stream, useEmbeddedColorManagement: false, validateImageData: false);
                loaded = new Bitmap(source);
            }
            catch
            {
                loaded = null;
            }
            _image?.Dispose();
            _image = loaded;
            _picture.Image = loaded;
        }

        private void ApplyScale()
        {
            if (_image == null) return;
            Rectangle work = Screen.FromControl(this).WorkingArea;
            float fit = FitRatio(_image.Size, work.Size);
            Size desired = new(
                Math.Max(1, (int)Math.Round(_image.Width * fit * _scale)),
                Math.Max(1, (int)Math.Round(_image.Height * fit * _scale)));
            Size window = Cap(desired, work.Size);
            Point center = new(Location.X + ClientSize.Width / 2, Location.Y + ClientSize.Height / 2);
            ClientSize = window;
            Location = Clamp(new Point(center.X - window.Width / 2, center.Y - window.Height / 2), window, work);
            LayoutPicture(desired);
        }

        private void LayoutPicture(Size desired)
        {
            if (desired.Width <= ClientSize.Width && desired.Height <= ClientSize.Height)
            {
                _picture.Dock = DockStyle.Fill;
                _picture.SizeMode = PictureBoxSizeMode.Zoom;
                return;
            }
            _picture.Dock = DockStyle.None;
            _picture.SizeMode = PictureBoxSizeMode.Zoom;
            _picture.Size = desired;
            _picture.Location = new Point((ClientSize.Width - desired.Width) / 2, (ClientSize.Height - desired.Height) / 2);
        }

        private void Browse(int delta)
        {
            int next = _index + delta;
            if (next < 0 || next >= _paths.Count) return;
            _index = next;
            ShowCurrent(Rectangle.Empty, keepCenter: true);
        }

        private static float FitRatio(Size image, Size box)
        {
            if (image.Width <= 0 || image.Height <= 0 || box.Width <= 0 || box.Height <= 0) return 1f;
            return Math.Min(1f, Math.Min((float)box.Width / image.Width, (float)box.Height / image.Height));
        }

        private static Size FitSize(Size image, Rectangle work)
        {
            float ratio = FitRatio(image, work.Size);
            return new Size(Math.Max(1, (int)Math.Round(image.Width * ratio)),
                Math.Max(1, (int)Math.Round(image.Height * ratio)));
        }

        private static Size Cap(Size size, Size box)
        {
            if (box.Width <= 0 || box.Height <= 0) return size;
            float ratio = Math.Min(1f, Math.Min((float)box.Width / size.Width, (float)box.Height / size.Height));
            return new Size(Math.Max(1, (int)Math.Round(size.Width * ratio)),
                Math.Max(1, (int)Math.Round(size.Height * ratio)));
        }

        private static Point Place(Rectangle item, Size size, Rectangle work)
        {
            const int gap = 8;
            var p = new Point(item.Right + gap, item.Top);
            if (p.X + size.Width <= work.Right) return Clamp(p, size, work);
            p = new Point(item.Left - gap - size.Width, item.Top);
            if (p.X >= work.Left) return Clamp(p, size, work);
            p = new Point(item.Left, item.Bottom + gap);
            if (p.Y + size.Height <= work.Bottom) return Clamp(p, size, work);
            p = new Point(item.Left, item.Top - gap - size.Height);
            if (p.Y >= work.Top) return Clamp(p, size, work);
            return new Point(work.Left + (work.Width - size.Width) / 2, work.Top + (work.Height - size.Height) / 2);
        }

        private static Point Clamp(Point p, Size size, Rectangle work)
            => new(
                Math.Clamp(p.X, work.Left, Math.Max(work.Left, work.Right - size.Width)),
                Math.Clamp(p.Y, work.Top, Math.Max(work.Top, work.Bottom - size.Height)));

        private void ImagePreviewForm_Deactivate(object sender, EventArgs e) => Hide();

        private void ImagePreviewForm_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Escape:
                    Hide();
                    break;
                case Keys.Left:
                    Browse(-1);
                    break;
                case Keys.Right:
                    Browse(1);
                    break;
                case Keys.Up:
                    _scale = Math.Clamp(_scale * 1.1f, 0.2f, 8f);
                    ApplyScale();
                    break;
                case Keys.Down:
                    _scale = Math.Clamp(_scale * 0.9f, 0.2f, 8f);
                    ApplyScale();
                    break;
                default:
                    return;
            }
            e.SuppressKeyPress = true;
        }

        private void PictureMouseWheel(object sender, MouseEventArgs e)
        {
            if (_image == null) return;
            _scale = Math.Clamp(_scale * (e.Delta > 0 ? 1.1f : 0.9f), 0.2f, 8f);
            ApplyScale();
            if (e is HandledMouseEventArgs hme) hme.Handled = true;
        }

        private void PictureMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Left) return;
            _panning = _picture.Dock == DockStyle.None;
            _dragging = !_panning;
            _dragStartScreen = Cursor.Position;
            _dragStartForm = Location;
            _panStartPicture = _picture.Location;
            Cursor = Cursors.Hand;
        }

        private void PictureMouseMove(object sender, MouseEventArgs e)
        {
            if (!_dragging && !_panning) return;
            Point cur = Cursor.Position;
            int dx = cur.X - _dragStartScreen.X, dy = cur.Y - _dragStartScreen.Y;
            if (_panning)
            {
                int minX = Math.Min(0, ClientSize.Width - _picture.Width);
                int minY = Math.Min(0, ClientSize.Height - _picture.Height);
                _picture.Location = new Point(
                    Math.Clamp(_panStartPicture.X + dx, minX, 0),
                    Math.Clamp(_panStartPicture.Y + dy, minY, 0));
            }
            else
            {
                Location = new Point(_dragStartForm.X + dx, _dragStartForm.Y + dy);
            }
        }

        private void PictureMouseUp(object sender, MouseEventArgs e)
        {
            _dragging = _panning = false;
            Cursor = Cursors.Default;
        }
    }

    /// <summary>每个聊天控件复用同一个预览窗；聊天控件销毁时一并释放。</summary>
    internal static class ImageRowPreview
    {
        private static readonly Dictionary<Control, ImagePreviewForm> Forms = [];

        public static void Show(Control host, ChatImagePreviewEventArgs e)
        {
            if (host == null || e?.Row?.Paths == null || e.Paths.Count == 0) return;
            if (!Forms.TryGetValue(host, out var form) || form.IsDisposed)
            {
                form = new ImagePreviewForm();
                Forms[host] = form;
                host.Disposed += (_, _) =>
                {
                    Forms.Remove(host);
                    form.Dispose();
                };
            }
            form.ShowRow(e);
        }
    }
}
