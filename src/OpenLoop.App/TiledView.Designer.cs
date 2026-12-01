namespace OpenLoop.App
{
    partial class TiledView
    {
        private System.ComponentModel.IContainer components = null;

        private Panel _host;

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                // 关平铺页（CloseTab）直接 Dispose，不经过 SetActive(false)：方块控件
                // 在这里退订真实簿事件并销毁，别让会话的 Book 挂着已销毁控件的订阅
                ReleaseTiles();
                _tick?.Stop();
                _tick?.Dispose();
                _layoutIdle?.Stop();
                _layoutIdle?.Dispose();
                _infoTip?.Dispose();
            }
            if (disposing && (components != null)) components.Dispose();
            base.Dispose(disposing);
        }

        private void InitializeComponent()
        {
            components = new System.ComponentModel.Container();

            _host = new Panel();

            SuspendLayout();

            _host.Dock = DockStyle.Fill;
            _host.Margin = new Padding(0);
            _host.BackColor = UiStyle.Page;

            AutoScaleMode = AutoScaleMode.Font;
            BackColor = UiStyle.Page;
            Dock = DockStyle.Fill;
            Controls.Add(_host);

            ResumeLayout(false);
        }
    }
}
