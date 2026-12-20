namespace OpenLoop.App
{
    partial class ImagePreviewForm
    {
        private System.ComponentModel.IContainer components = null;
        private PictureBox _picture;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                components?.Dispose();
                _image?.Dispose();
                _image = null;
            }
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();
            _picture = new PictureBox();
            ((System.ComponentModel.ISupportInitialize)_picture).BeginInit();
            SuspendLayout();
            _picture.Dock = DockStyle.Fill;
            _picture.SizeMode = PictureBoxSizeMode.Zoom;
            _picture.TabStop = false;
            _picture.MouseDown += PictureMouseDown;
            _picture.MouseMove += PictureMouseMove;
            _picture.MouseUp += PictureMouseUp;
            _picture.MouseWheel += PictureMouseWheel;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Color.Black;
            ClientSize = new Size(480, 360);
            Controls.Add(_picture);
            FormBorderStyle = FormBorderStyle.None;
            KeyPreview = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Deactivate += ImagePreviewForm_Deactivate;
            KeyDown += ImagePreviewForm_KeyDown;
            ((System.ComponentModel.ISupportInitialize)_picture).EndInit();
            ResumeLayout(false);
        }
    }
}
