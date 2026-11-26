using System.Windows.Forms;

namespace WindowsFormsApp2
{
    /// <summary>
    /// 开启双缓冲的 PictureBox：合成预览在拖拽时频繁重绘，双缓冲可避免闪烁。
    /// 同时允许获取焦点，这样鼠标滚轮事件才会落到它身上。
    /// </summary>
    public class DoubleBufferedPictureBox : PictureBox
    {
        public DoubleBufferedPictureBox()
        {
            SetStyle(ControlStyles.Selectable, true);
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            UpdateStyles();
            TabStop = true;
        }

        protected override void OnMouseEnter(System.EventArgs e)
        {
            base.OnMouseEnter(e);
            if (!Focused) Focus();
        }
    }
}
