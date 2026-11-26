
namespace WindowsFormsApp2
{
    partial class Form1
    {
        /// <summary>
        /// 必需的设计器变量。
        /// </summary>
        private System.ComponentModel.IContainer components = null;

        /// <summary>
        /// 清理所有正在使用的资源。
        /// </summary>
        /// <param name="disposing">如果应释放托管资源，为 true；否则为 false。</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing && (components != null))
            {
                components.Dispose();
            }
            base.Dispose(disposing);
        }

        #region Windows 窗体设计器生成的代码

        private System.Windows.Forms.SplitContainer splitMain;
        private System.Windows.Forms.Panel topBar;
        private System.Windows.Forms.Label lblDevice;
        private System.Windows.Forms.ComboBox cmbDevice;
        private System.Windows.Forms.Button btnRefresh;
        private System.Windows.Forms.Button btnOpenClose;
        private System.Windows.Forms.Button btnCapture;
        private DoubleBufferedPictureBox picPreview;
        private System.Windows.Forms.SplitContainer splitRight;
        private System.Windows.Forms.Panel clothingPanel;
        private System.Windows.Forms.Button btnSelectClothing;
        private System.Windows.Forms.CheckBox chkVton;
        private System.Windows.Forms.PictureBox picClothing;
        private System.Windows.Forms.Panel resultPanel;
        private System.Windows.Forms.Label lblResultTitle;
        private System.Windows.Forms.Button btnTryOn;
        private System.Windows.Forms.Label lblRotation;
        private System.Windows.Forms.TrackBar tbRotation;
        private System.Windows.Forms.Label lblOffsetX;
        private System.Windows.Forms.TrackBar tbOffsetX;
        private System.Windows.Forms.Label lblOffsetY;
        private System.Windows.Forms.TrackBar tbOffsetY;
        private System.Windows.Forms.Label lblScale;
        private System.Windows.Forms.TrackBar tbScale;
        private System.Windows.Forms.Label lblOffsetInfo;
        private System.Windows.Forms.CheckBox chkSkeleton;
        private System.Windows.Forms.Label lblMode;
        private System.Windows.Forms.ComboBox cmbMode;
        private System.Windows.Forms.Label lblAdjustInfo;
        private System.Windows.Forms.Label lblTrackInfo;
        private System.Windows.Forms.Label lblArHint;
        private System.Windows.Forms.Label lblStatus;
        private System.Windows.Forms.OpenFileDialog ofdClothing;

        /// <summary>
        /// 设计器支持所需的方法 - 不要修改
        /// 使用代码编辑器修改此方法的内容。
        /// </summary>
        private void InitializeComponent()
        {
            this.splitMain = new System.Windows.Forms.SplitContainer();
            this.topBar = new System.Windows.Forms.Panel();
            this.lblDevice = new System.Windows.Forms.Label();
            this.cmbDevice = new System.Windows.Forms.ComboBox();
            this.btnRefresh = new System.Windows.Forms.Button();
            this.btnOpenClose = new System.Windows.Forms.Button();
            this.btnCapture = new System.Windows.Forms.Button();
            this.picPreview = new DoubleBufferedPictureBox();
            this.splitRight = new System.Windows.Forms.SplitContainer();
            this.clothingPanel = new System.Windows.Forms.Panel();
            this.btnSelectClothing = new System.Windows.Forms.Button();
            this.chkVton = new System.Windows.Forms.CheckBox();
            this.picClothing = new System.Windows.Forms.PictureBox();
            this.resultPanel = new System.Windows.Forms.Panel();
            this.lblResultTitle = new System.Windows.Forms.Label();
            this.btnTryOn = new System.Windows.Forms.Button();
            this.lblRotation = new System.Windows.Forms.Label();
            this.tbRotation = new System.Windows.Forms.TrackBar();
            this.lblOffsetX = new System.Windows.Forms.Label();
            this.tbOffsetX = new System.Windows.Forms.TrackBar();
            this.lblOffsetY = new System.Windows.Forms.Label();
            this.tbOffsetY = new System.Windows.Forms.TrackBar();
            this.lblScale = new System.Windows.Forms.Label();
            this.tbScale = new System.Windows.Forms.TrackBar();
            this.lblOffsetInfo = new System.Windows.Forms.Label();
            this.chkSkeleton = new System.Windows.Forms.CheckBox();
            this.lblMode = new System.Windows.Forms.Label();
            this.cmbMode = new System.Windows.Forms.ComboBox();
            this.lblAdjustInfo = new System.Windows.Forms.Label();
            this.lblTrackInfo = new System.Windows.Forms.Label();
            this.lblArHint = new System.Windows.Forms.Label();
            this.lblStatus = new System.Windows.Forms.Label();
            this.ofdClothing = new System.Windows.Forms.OpenFileDialog();
            ((System.ComponentModel.ISupportInitialize)(this.splitMain)).BeginInit();
            this.splitMain.Panel1.SuspendLayout();
            this.splitMain.Panel2.SuspendLayout();
            this.splitMain.SuspendLayout();
            this.topBar.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.picPreview)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.splitRight)).BeginInit();
            this.splitRight.Panel1.SuspendLayout();
            this.splitRight.Panel2.SuspendLayout();
            this.splitRight.SuspendLayout();
            this.clothingPanel.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.picClothing)).BeginInit();
            this.resultPanel.SuspendLayout();
            ((System.ComponentModel.ISupportInitialize)(this.tbRotation)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.tbOffsetX)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.tbOffsetY)).BeginInit();
            ((System.ComponentModel.ISupportInitialize)(this.tbScale)).BeginInit();
            this.SuspendLayout();
            // 
            // splitMain
            // 
            this.splitMain.Dock = System.Windows.Forms.DockStyle.Fill;
            this.splitMain.FixedPanel = System.Windows.Forms.FixedPanel.Panel2;
            this.splitMain.Location = new System.Drawing.Point(0, 0);
            this.splitMain.Name = "splitMain";
            this.splitMain.Panel1.Controls.Add(this.picPreview);
            this.splitMain.Panel1.Controls.Add(this.topBar);
            this.splitMain.Panel1MinSize = 360;
            this.splitMain.Panel2.Controls.Add(this.splitRight);
            this.splitMain.Panel2MinSize = 300;
            this.splitMain.Size = new System.Drawing.Size(1180, 696);
            this.splitMain.SplitterDistance = 640;
            this.splitMain.TabIndex = 0;
            // 
            // topBar
            // 
            this.topBar.Controls.Add(this.lblDevice);
            this.topBar.Controls.Add(this.cmbDevice);
            this.topBar.Controls.Add(this.btnRefresh);
            this.topBar.Controls.Add(this.btnOpenClose);
            this.topBar.Controls.Add(this.btnCapture);
            this.topBar.Dock = System.Windows.Forms.DockStyle.Top;
            this.topBar.Location = new System.Drawing.Point(0, 0);
            this.topBar.Name = "topBar";
            this.topBar.Size = new System.Drawing.Size(640, 44);
            this.topBar.TabIndex = 1;
            // 
            // lblDevice
            // 
            this.lblDevice.AutoSize = true;
            this.lblDevice.Location = new System.Drawing.Point(8, 14);
            this.lblDevice.Name = "lblDevice";
            this.lblDevice.Size = new System.Drawing.Size(59, 17);
            this.lblDevice.TabIndex = 0;
            this.lblDevice.Text = "摄像头：";
            // 
            // cmbDevice
            // 
            this.cmbDevice.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cmbDevice.FormattingEnabled = true;
            this.cmbDevice.Location = new System.Drawing.Point(76, 10);
            this.cmbDevice.Name = "cmbDevice";
            this.cmbDevice.Size = new System.Drawing.Size(200, 25);
            this.cmbDevice.TabIndex = 1;
            // 
            // btnRefresh
            // 
            this.btnRefresh.Location = new System.Drawing.Point(286, 8);
            this.btnRefresh.Name = "btnRefresh";
            this.btnRefresh.Size = new System.Drawing.Size(62, 28);
            this.btnRefresh.TabIndex = 2;
            this.btnRefresh.Text = "刷新";
            this.btnRefresh.UseVisualStyleBackColor = true;
            this.btnRefresh.Click += new System.EventHandler(this.btnRefresh_Click);
            // 
            // btnOpenClose
            // 
            this.btnOpenClose.Location = new System.Drawing.Point(354, 8);
            this.btnOpenClose.Name = "btnOpenClose";
            this.btnOpenClose.Size = new System.Drawing.Size(112, 28);
            this.btnOpenClose.TabIndex = 3;
            this.btnOpenClose.Text = "打开摄像头";
            this.btnOpenClose.UseVisualStyleBackColor = true;
            this.btnOpenClose.Click += new System.EventHandler(this.btnOpenClose_Click);
            // 
            // btnCapture
            // 
            this.btnCapture.Location = new System.Drawing.Point(472, 8);
            this.btnCapture.Name = "btnCapture";
            this.btnCapture.Size = new System.Drawing.Size(96, 28);
            this.btnCapture.TabIndex = 4;
            this.btnCapture.Text = "抓拍保存";
            this.btnCapture.UseVisualStyleBackColor = true;
            this.btnCapture.Click += new System.EventHandler(this.btnCapture_Click);
            // 
            // picPreview
            // 
            this.picPreview.BackColor = System.Drawing.Color.Black;
            this.picPreview.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            this.picPreview.Dock = System.Windows.Forms.DockStyle.Fill;
            this.picPreview.Location = new System.Drawing.Point(0, 44);
            this.picPreview.Name = "picPreview";
            this.picPreview.Size = new System.Drawing.Size(640, 652);
            this.picPreview.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom;
            this.picPreview.TabIndex = 0;
            this.picPreview.TabStop = false;
            this.picPreview.MouseDown += new System.Windows.Forms.MouseEventHandler(this.picPreview_MouseDown);
            this.picPreview.MouseMove += new System.Windows.Forms.MouseEventHandler(this.picPreview_MouseMove);
            this.picPreview.MouseUp += new System.Windows.Forms.MouseEventHandler(this.picPreview_MouseUp);
            this.picPreview.MouseWheel += new System.Windows.Forms.MouseEventHandler(this.picPreview_MouseWheel);
            // 
            // splitRight
            // 
            this.splitRight.Dock = System.Windows.Forms.DockStyle.Fill;
            this.splitRight.FixedPanel = System.Windows.Forms.FixedPanel.Panel1;
            this.splitRight.Location = new System.Drawing.Point(0, 0);
            this.splitRight.Name = "splitRight";
            this.splitRight.Orientation = System.Windows.Forms.Orientation.Horizontal;
            this.splitRight.Panel1.Controls.Add(this.clothingPanel);
            this.splitRight.Panel1MinSize = 120;
            this.splitRight.Panel2.Controls.Add(this.resultPanel);
            this.splitRight.Panel2MinSize = 260;
            this.splitRight.Size = new System.Drawing.Size(536, 696);
            this.splitRight.SplitterDistance = 220;
            this.splitRight.TabIndex = 0;
            // 
            // clothingPanel
            // 
            this.clothingPanel.Controls.Add(this.picClothing);
            this.clothingPanel.Controls.Add(this.chkVton);
            this.clothingPanel.Controls.Add(this.btnSelectClothing);
            this.clothingPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            this.clothingPanel.Location = new System.Drawing.Point(0, 0);
            this.clothingPanel.Name = "clothingPanel";
            this.clothingPanel.Padding = new System.Windows.Forms.Padding(8, 8, 8, 4);
            this.clothingPanel.Size = new System.Drawing.Size(536, 220);
            this.clothingPanel.TabIndex = 0;
            // 
            // btnSelectClothing
            // 
            this.btnSelectClothing.Dock = System.Windows.Forms.DockStyle.Top;
            this.btnSelectClothing.Location = new System.Drawing.Point(8, 8);
            this.btnSelectClothing.Name = "btnSelectClothing";
            this.btnSelectClothing.Size = new System.Drawing.Size(520, 32);
            this.btnSelectClothing.TabIndex = 0;
            this.btnSelectClothing.Text = "选择本地服装图";
            this.btnSelectClothing.UseVisualStyleBackColor = true;
            this.btnSelectClothing.Click += new System.EventHandler(this.btnSelectClothing_Click);
            // 
            // chkVton
            // 
            this.chkVton.Dock = System.Windows.Forms.DockStyle.Bottom;
            this.chkVton.Location = new System.Drawing.Point(8, 190);
            this.chkVton.Name = "chkVton";
            this.chkVton.Size = new System.Drawing.Size(520, 26);
            this.chkVton.TabIndex = 2;
            this.chkVton.Text = "启用 Lucy V-TON 远程推理（需先启动本地 Python 服务）";
            this.chkVton.UseVisualStyleBackColor = true;
            // 
            // picClothing
            // 
            this.picClothing.BackColor = System.Drawing.Color.FromArgb(((int)(((byte)(245)))), ((int)(((byte)(245)))), ((int)(((byte)(245)))));
            this.picClothing.BorderStyle = System.Windows.Forms.BorderStyle.FixedSingle;
            this.picClothing.Dock = System.Windows.Forms.DockStyle.Fill;
            this.picClothing.Location = new System.Drawing.Point(8, 40);
            this.picClothing.Name = "picClothing";
            this.picClothing.Size = new System.Drawing.Size(520, 176);
            this.picClothing.SizeMode = System.Windows.Forms.PictureBoxSizeMode.Zoom;
            this.picClothing.TabIndex = 1;
            this.picClothing.TabStop = false;
            // 
            // resultPanel
            // 
            this.resultPanel.Controls.Add(this.lblArHint);
            this.resultPanel.Controls.Add(this.lblTrackInfo);
            this.resultPanel.Controls.Add(this.cmbMode);
            this.resultPanel.Controls.Add(this.lblMode);
            this.resultPanel.Controls.Add(this.chkSkeleton);
            this.resultPanel.Controls.Add(this.lblOffsetInfo);
            this.resultPanel.Controls.Add(this.lblScale);
            this.resultPanel.Controls.Add(this.tbScale);
            this.resultPanel.Controls.Add(this.tbOffsetY);
            this.resultPanel.Controls.Add(this.lblOffsetY);
            this.resultPanel.Controls.Add(this.tbOffsetX);
            this.resultPanel.Controls.Add(this.lblOffsetX);
            this.resultPanel.Controls.Add(this.lblAdjustInfo);
            this.resultPanel.Controls.Add(this.tbRotation);
            this.resultPanel.Controls.Add(this.lblRotation);
            this.resultPanel.Controls.Add(this.btnTryOn);
            this.resultPanel.Controls.Add(this.lblResultTitle);
            this.resultPanel.AutoScroll = true;
            this.resultPanel.Dock = System.Windows.Forms.DockStyle.Fill;
            this.resultPanel.Location = new System.Drawing.Point(0, 0);
            this.resultPanel.Name = "resultPanel";
            this.resultPanel.Size = new System.Drawing.Size(536, 472);
            this.resultPanel.TabIndex = 0;
            // 
            // lblResultTitle
            // 
            this.lblResultTitle.AutoSize = true;
            this.lblResultTitle.Font = new System.Drawing.Font("Microsoft YaHei UI", 9F, System.Drawing.FontStyle.Bold);
            this.lblResultTitle.Location = new System.Drawing.Point(8, 8);
            this.lblResultTitle.Name = "lblResultTitle";
            this.lblResultTitle.Size = new System.Drawing.Size(300, 17);
            this.lblResultTitle.TabIndex = 0;
            this.lblResultTitle.Text = "实时贴合（AR）：服装跟随人脸自动贴合到画面";
            // 
            // btnTryOn
            // 
            this.btnTryOn.Location = new System.Drawing.Point(8, 30);
            this.btnTryOn.Name = "btnTryOn";
            this.btnTryOn.Size = new System.Drawing.Size(140, 32);
            this.btnTryOn.TabIndex = 1;
            this.btnTryOn.Text = "开启实时贴合";
            this.btnTryOn.UseVisualStyleBackColor = true;
            this.btnTryOn.Click += new System.EventHandler(this.btnTryOn_Click);
            // 
            // lblRotation
            // 
            this.lblRotation.AutoSize = true;
            this.lblRotation.Location = new System.Drawing.Point(160, 39);
            this.lblRotation.Name = "lblRotation";
            this.lblRotation.Size = new System.Drawing.Size(35, 17);
            this.lblRotation.TabIndex = 2;
            this.lblRotation.Text = "旋转";
            // 
            // tbRotation
            // 
            this.tbRotation.AutoSize = false;
            this.tbRotation.Enabled = false;
            this.tbRotation.LargeChange = 5;
            this.tbRotation.Location = new System.Drawing.Point(198, 28);
            this.tbRotation.Maximum = 45;
            this.tbRotation.Minimum = -45;
            this.tbRotation.Name = "tbRotation";
            this.tbRotation.Size = new System.Drawing.Size(200, 40);
            this.tbRotation.SmallChange = 1;
            this.tbRotation.TabIndex = 3;
            this.tbRotation.TickFrequency = 15;
            this.tbRotation.Scroll += new System.EventHandler(this.tbRotation_Scroll);
            // 
            // lblOffsetX
            // 
            this.lblOffsetX.AutoSize = true;
            this.lblOffsetX.Location = new System.Drawing.Point(8, 288);
            this.lblOffsetX.Name = "lblOffsetX";
            this.lblOffsetX.Size = new System.Drawing.Size(44, 17);
            this.lblOffsetX.TabIndex = 7;
            this.lblOffsetX.Text = "X 偏移";
            // 
            // tbOffsetX
            // 
            this.tbOffsetX.AutoSize = false;
            this.tbOffsetX.LargeChange = 10;
            this.tbOffsetX.Location = new System.Drawing.Point(70, 276);
            this.tbOffsetX.Maximum = 50;
            this.tbOffsetX.Minimum = -50;
            this.tbOffsetX.Name = "tbOffsetX";
            this.tbOffsetX.Size = new System.Drawing.Size(240, 40);
            this.tbOffsetX.SmallChange = 1;
            this.tbOffsetX.TabIndex = 8;
            this.tbOffsetX.TickFrequency = 25;
            this.tbOffsetX.Value = 0;
            this.tbOffsetX.Scroll += new System.EventHandler(this.tbOffsetX_Scroll);
            // 
            // lblOffsetY
            // 
            this.lblOffsetY.AutoSize = true;
            this.lblOffsetY.Location = new System.Drawing.Point(8, 333);
            this.lblOffsetY.Name = "lblOffsetY";
            this.lblOffsetY.Size = new System.Drawing.Size(44, 17);
            this.lblOffsetY.TabIndex = 9;
            this.lblOffsetY.Text = "Y 偏移";
            // 
            // tbOffsetY
            // 
            this.tbOffsetY.AutoSize = false;
            this.tbOffsetY.LargeChange = 10;
            this.tbOffsetY.Location = new System.Drawing.Point(70, 321);
            this.tbOffsetY.Maximum = 80;
            this.tbOffsetY.Minimum = -80;
            this.tbOffsetY.Name = "tbOffsetY";
            this.tbOffsetY.Size = new System.Drawing.Size(240, 40);
            this.tbOffsetY.SmallChange = 1;
            this.tbOffsetY.TabIndex = 10;
            this.tbOffsetY.TickFrequency = 20;
            this.tbOffsetY.Value = 0;
            this.tbOffsetY.Scroll += new System.EventHandler(this.tbOffsetY_Scroll);
            // 
            // lblScale
            // 
            this.lblScale.AutoSize = true;
            this.lblScale.Location = new System.Drawing.Point(8, 418);
            this.lblScale.Name = "lblScale";
            this.lblScale.Size = new System.Drawing.Size(44, 17);
            this.lblScale.TabIndex = 15;
            this.lblScale.Text = "缩放";
            // 
            // tbScale
            // 
            this.tbScale.AutoSize = false;
            this.tbScale.LargeChange = 10;
            this.tbScale.Location = new System.Drawing.Point(70, 406);
            this.tbScale.Maximum = 200;
            this.tbScale.Minimum = 50;
            this.tbScale.Name = "tbScale";
            this.tbScale.Size = new System.Drawing.Size(240, 40);
            this.tbScale.SmallChange = 1;
            this.tbScale.TabIndex = 16;
            this.tbScale.TickFrequency = 25;
            this.tbScale.Value = 100;
            this.tbScale.Scroll += new System.EventHandler(this.tbScale_Scroll);
            // 
            // lblOffsetInfo
            // 
            this.lblOffsetInfo.AutoSize = true;
            this.lblOffsetInfo.Location = new System.Drawing.Point(330, 288);
            this.lblOffsetInfo.Name = "lblOffsetInfo";
            this.lblOffsetInfo.Size = new System.Drawing.Size(120, 17);
            this.lblOffsetInfo.TabIndex = 11;
            this.lblOffsetInfo.Text = "X 偏移 0 px / Y 偏移 0 px";
            // 
            // chkSkeleton
            // 
            this.chkSkeleton.AutoSize = true;
            this.chkSkeleton.Checked = true;
            this.chkSkeleton.CheckState = System.Windows.Forms.CheckState.Checked;
            this.chkSkeleton.Location = new System.Drawing.Point(8, 370);
            this.chkSkeleton.Name = "chkSkeleton";
            this.chkSkeleton.Size = new System.Drawing.Size(150, 21);
            this.chkSkeleton.TabIndex = 12;
            this.chkSkeleton.Text = "显示骨架调试线";
            this.chkSkeleton.UseVisualStyleBackColor = true;
            this.chkSkeleton.CheckedChanged += new System.EventHandler(this.chkSkeleton_CheckedChanged);
            // 
            // lblMode
            // 
            this.lblMode.AutoSize = true;
            this.lblMode.Location = new System.Drawing.Point(216, 372);
            this.lblMode.Name = "lblMode";
            this.lblMode.Size = new System.Drawing.Size(59, 17);
            this.lblMode.TabIndex = 13;
            this.lblMode.Text = "显示模式";
            // 
            // cmbMode
            // 
            this.cmbMode.DropDownStyle = System.Windows.Forms.ComboBoxStyle.DropDownList;
            this.cmbMode.FormattingEnabled = true;
            this.cmbMode.Items.AddRange(new object[] {
            "仅显示骨架",
            "骨架 + 挂衣",
            "纯挂衣"});
            this.cmbMode.Location = new System.Drawing.Point(282, 368);
            this.cmbMode.Name = "cmbMode";
            this.cmbMode.Size = new System.Drawing.Size(180, 25);
            this.cmbMode.TabIndex = 14;
            this.cmbMode.SelectedIndex = 0;
            this.cmbMode.SelectedIndexChanged += new System.EventHandler(this.cmbMode_SelectedIndexChanged);
            // 
            // lblAdjustInfo
            // 
            this.lblAdjustInfo.AutoSize = true;
            this.lblAdjustInfo.Location = new System.Drawing.Point(404, 39);
            this.lblAdjustInfo.Name = "lblAdjustInfo";
            this.lblAdjustInfo.Size = new System.Drawing.Size(120, 17);
            this.lblAdjustInfo.TabIndex = 4;
            this.lblAdjustInfo.Text = "缩放 100% / 旋转 0°";
            // 
            // lblTrackInfo
            // 
            this.lblTrackInfo.AutoSize = true;
            this.lblTrackInfo.Location = new System.Drawing.Point(8, 74);
            this.lblTrackInfo.Name = "lblTrackInfo";
            this.lblTrackInfo.Size = new System.Drawing.Size(90, 17);
            this.lblTrackInfo.TabIndex = 5;
            this.lblTrackInfo.Text = "追踪：未开启";
            // 
            // lblArHint
            // 
            this.lblArHint.Location = new System.Drawing.Point(8, 100);
            this.lblArHint.Name = "lblArHint";
            this.lblArHint.Size = new System.Drawing.Size(500, 178);
            this.lblArHint.TabIndex = 6;
            this.lblArHint.Text = "操作说明：\r\n· 站到画面中央，把头放进虚线圆框、肩膀对齐肩线\r\n· 显示模式默认「仅显示骨架」：先确认肩/颈/胸/髋关键点跟得稳\r\n· 切到「骨架 + 挂衣」后，服装按骨架锚点穿到身上\r\n· 鼠标左键拖拽：微调服装位置；鼠标滚轮：微调服装比例\r\n· 滑块「旋转」：微调服装角度\r\n· 滑块「X 偏移 / Y 偏移」：快捷校准水平与垂直位置（衣服偏低就往上拉）\r\n· 勾选「启用 Lucy V-TON」：改用本地 Python 视频模型逐帧渲染布料动态";
            // 
            // lblStatus
            // 
            this.lblStatus.Dock = System.Windows.Forms.DockStyle.Bottom;
            this.lblStatus.Location = new System.Drawing.Point(0, 696);
            this.lblStatus.Name = "lblStatus";
            this.lblStatus.Padding = new System.Windows.Forms.Padding(8, 4, 0, 0);
            this.lblStatus.Size = new System.Drawing.Size(1180, 24);
            this.lblStatus.TabIndex = 1;
            this.lblStatus.Text = "就绪（纯本地实时 AR，不联网）";
            // 
            // ofdClothing
            // 
            this.ofdClothing.Filter = "图片文件|*.jpg;*.jpeg;*.png;*.bmp|所有文件|*.*";
            this.ofdClothing.Title = "选择服装图片";
            // 
            // Form1
            // 
            // 显式指定 DPI 基准与缩放模式：
            // 设计器原本缺失这两项，AutoScaleDimensions 为空时最大化 / 跨 DPI 显示器
            // 会把绝对定位的子控件按 0 倍缩放，导致右侧面板控件全部"消失"。
            this.AutoScaleDimensions = new System.Drawing.SizeF(96F, 96F);
            this.AutoScaleMode = System.Windows.Forms.AutoScaleMode.Dpi;
            this.ClientSize = new System.Drawing.Size(1180, 720);
            this.Controls.Add(this.splitMain);
            this.Controls.Add(this.lblStatus);
            this.Font = new System.Drawing.Font("Microsoft YaHei UI", 9F);
            this.MinimumSize = new System.Drawing.Size(1000, 640);
            this.Name = "Form1";
            this.StartPosition = System.Windows.Forms.FormStartPosition.CenterScreen;
            this.Text = "虚拟试衣 Demo（.NET Framework 4.8 / 本地 AR + Lucy V-TON）";
            ((System.ComponentModel.ISupportInitialize)(this.splitMain)).EndInit();
            this.splitMain.Panel1.ResumeLayout(false);
            this.splitMain.Panel2.ResumeLayout(false);
            this.splitMain.ResumeLayout(false);
            this.topBar.ResumeLayout(false);
            this.topBar.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.picPreview)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.splitRight)).EndInit();
            this.splitRight.Panel1.ResumeLayout(false);
            this.splitRight.Panel2.ResumeLayout(false);
            this.splitRight.ResumeLayout(false);
            this.clothingPanel.ResumeLayout(false);
            ((System.ComponentModel.ISupportInitialize)(this.picClothing)).EndInit();
            this.resultPanel.ResumeLayout(false);
            this.resultPanel.PerformLayout();
            ((System.ComponentModel.ISupportInitialize)(this.tbRotation)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.tbOffsetX)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.tbOffsetY)).EndInit();
            ((System.ComponentModel.ISupportInitialize)(this.tbScale)).EndInit();
            this.ResumeLayout(false);
            this.PerformLayout();

        }

        #endregion
    }
}
