using System;
using System.Drawing;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using YmodemIapTool.Util;
using YmodemIapTool.Ymodem;

namespace YmodemIapTool
{
    /// <summary>主界面: 串口 YMODEM IAP 升级上位机</summary>
    public class MainForm : Form
    {
        // ---------------- 串口区 ----------------
        private ComboBox cmbPort;
        private ComboBox cmbBaud;
        private ComboBox cmbDataBits;
        private ComboBox cmbParity;
        private ComboBox cmbStopBits;
        private ComboBox cmbHandshake;
        private CheckBox chkDtr;
        private CheckBox chkRts;
        private Button btnRefresh;
        private Button btnOpen;
        private Label lblPortState;

        // ---------------- 文件区 ----------------
        private TextBox txtFile;
        private Button btnBrowse;
        private Label lblFileInfo;

        // ---------------- 升级操作 ----------------
        private ComboBox cmbMode;
        private ComboBox cmbPacketSize;
        private CheckBox chkSendCmd;
        private TextBox txtCmd;
        private ComboBox cmbCmdMode;
        private NumericUpDown numCmdDelay;
        private Button btnSendCmd;
        private CheckBox chkEndPacket;
        private Button btnStart;
        private Button btnCancel;
        private ProgressBar progressBar;
        private Label lblStatus;

        // ---------------- 日志区 ----------------
        private ComboBox cmbEncoding;
        private ComboBox cmbDisplay;
        private CheckBox chkAutoScroll;
        private CheckBox chkTimestamp;
        private Button btnClearLog;
        private Button btnSaveLog;
        private RichTextBox rtbLog;

        private SerialPort _serial;
        private YmodemSender _sender;
        private volatile bool _transferring;

        // 握手捕获: 空闲监听期间收到的 'C'/NAK，供升级时立即使用
        private volatile byte _pendingHandshake;
        private long _pendingHandshakeTicks;

        private DateTime _progressStartUtc;

        public MainForm()
        {
            BuildUi();
            InitDefaults();
            ScanPorts();
        }

        // ==================================================================
        //  界面构建
        //  布局说明: 所有控件使用固定坐标 + 固定尺寸(最朴素的 WinForms 布局)，
        //  控件大小写死不会被拉伸变形；窗口设为不小于设计尺寸，任何缩放下
        //  所有控件都完整可见。只有日志框跟随窗口伸缩。
        // ==================================================================

        private void BuildUi()
        {
            SuspendLayout();

            Text = "YMODEM 串口 IAP 升级上位机";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            Size = new Size(1120, 720);
            MinimumSize = new Size(1120, 720);   // 不允许缩得比设计尺寸小, 保证控件永不被裁
            MaximizeBox = true;
            Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point, ((byte)(134)));

            // ==================== 串口设置 ====================
            GroupBox grpSerial = new GroupBox();
            grpSerial.Text = "串口设置(检测 / 切换通道)";
            grpSerial.Location = new Point(8, 8);
            grpSerial.Size = new Size(1088, 92);
            Controls.Add(grpSerial);

            At(grpSerial, MkLabel("端口:"), 12, 26, 40, 20);
            cmbPort = MkCombo();
            At(grpSerial, cmbPort, 52, 22, 92, 24);

            btnRefresh = MkButton("刷新", BtnRefresh_Click);
            At(grpSerial, btnRefresh, 152, 21, 60, 26);

            At(grpSerial, MkLabel("波特率:"), 220, 26, 52, 20);
            cmbBaud = MkCombo();
            cmbBaud.DropDownStyle = ComboBoxStyle.DropDown;
            At(grpSerial, cmbBaud, 272, 22, 92, 24);

            At(grpSerial, MkLabel("数据位:"), 372, 26, 52, 20);
            cmbDataBits = MkCombo();
            At(grpSerial, cmbDataBits, 424, 22, 56, 24);

            At(grpSerial, MkLabel("校验:"), 488, 26, 40, 20);
            cmbParity = MkCombo();
            At(grpSerial, cmbParity, 528, 22, 86, 24);

            At(grpSerial, MkLabel("停止位:"), 622, 26, 52, 20);
            cmbStopBits = MkCombo();
            At(grpSerial, cmbStopBits, 674, 22, 70, 24);

            At(grpSerial, MkLabel("流控:"), 12, 60, 40, 20);
            cmbHandshake = MkCombo();
            At(grpSerial, cmbHandshake, 52, 56, 130, 24);

            chkDtr = MkCheck("DTR");
            chkDtr.CheckedChanged += ChkDtr_CheckedChanged;
            At(grpSerial, chkDtr, 192, 58, 56, 22);

            chkRts = MkCheck("RTS");
            chkRts.CheckedChanged += ChkRts_CheckedChanged;
            At(grpSerial, chkRts, 252, 58, 56, 22);

            btnOpen = MkButton("打开串口", BtnOpen_Click);
            At(grpSerial, btnOpen, 318, 55, 100, 28);

            lblPortState = new Label();
            lblPortState.Text = "● 未连接";
            lblPortState.ForeColor = Color.Gray;
            lblPortState.TextAlign = ContentAlignment.MiddleLeft;
            At(grpSerial, lblPortState, 430, 59, 320, 22);

            // ==================== 升级固件文件 ====================
            GroupBox grpFile = new GroupBox();
            grpFile.Text = "升级固件文件";
            grpFile.Location = new Point(8, 106);
            grpFile.Size = new Size(1088, 78);
            Controls.Add(grpFile);

            At(grpFile, MkLabel("文件:"), 12, 26, 40, 20);
            txtFile = new TextBox();
            txtFile.Leave += delegate { UpdateFileInfo(); };
            txtFile.DoubleClick += BtnBrowse_Click;          // 双击输入框也能打开文件选择
            At(grpFile, txtFile, 52, 22, 870, 24);

            btnBrowse = MkButton("浏览...", BtnBrowse_Click);   // ← 选择固件文件
            At(grpFile, btnBrowse, 932, 21, 80, 26);

            lblFileInfo = new Label();
            lblFileInfo.Text = "未选择文件";
            lblFileInfo.ForeColor = Color.DimGray;
            lblFileInfo.TextAlign = ContentAlignment.MiddleLeft;
            At(grpFile, lblFileInfo, 12, 52, 1000, 22);

            // ==================== 升级操作 ====================
            GroupBox grpUp = new GroupBox();
            grpUp.Text = "升级操作";
            grpUp.Location = new Point(8, 190);
            grpUp.Size = new Size(1088, 118);
            Controls.Add(grpUp);

            At(grpUp, MkLabel("升级模式:"), 12, 28, 62, 20);
            cmbMode = MkCombo();
            cmbMode.Items.AddRange(new object[] { "上位机主动 (先发 'C')", "设备主动 (等待设备)" });
            cmbMode.SelectedIndex = 0;
            At(grpUp, cmbMode, 74, 24, 170, 24);

            At(grpUp, MkLabel("包长:"), 252, 28, 40, 20);
            cmbPacketSize = MkCombo();
            cmbPacketSize.Items.AddRange(new object[] { 1024, 128 });
            cmbPacketSize.SelectedIndex = 0;
            At(grpUp, cmbPacketSize, 292, 24, 76, 24);

            chkSendCmd = MkCheck("升级前发送命令:");
            At(grpUp, chkSendCmd, 378, 27, 140, 22);

            txtCmd = new TextBox();
            txtCmd.Text = "7E 01 02 00 00 FE 7E";
            At(grpUp, txtCmd, 522, 24, 200, 24);

            cmbCmdMode = MkCombo();
            cmbCmdMode.Items.AddRange(new object[] { "HEX", "文本" });
            cmbCmdMode.SelectedIndex = 0;
            At(grpUp, cmbCmdMode, 728, 24, 66, 24);

            At(grpUp, MkLabel("延时(ms):"), 12, 60, 60, 20);
            numCmdDelay = new NumericUpDown();
            numCmdDelay.Minimum = 0;
            numCmdDelay.Maximum = 60000;
            numCmdDelay.Increment = 100;
            numCmdDelay.Value = 500;
            At(grpUp, numCmdDelay, 74, 56, 70, 24);

            btnSendCmd = MkButton("手动发送", BtnSendCmd_Click);
            At(grpUp, btnSendCmd, 152, 55, 84, 26);

            chkEndPacket = MkCheck("EOT 后发空 Block 0(设备需要)");
            chkEndPacket.Checked = true;
            At(grpUp, chkEndPacket, 246, 58, 210, 22);

            btnStart = MkButton("开始升级", BtnStart_Click);
            btnStart.BackColor = Color.FromArgb(0, 120, 215);
            btnStart.ForeColor = Color.White;
            btnStart.FlatStyle = FlatStyle.Flat;
            At(grpUp, btnStart, 466, 54, 100, 28);

            btnCancel = MkButton("取消", BtnCancel_Click);
            btnCancel.Enabled = false;
            At(grpUp, btnCancel, 574, 55, 70, 26);

            progressBar = new ProgressBar();
            progressBar.Minimum = 0;
            progressBar.Maximum = 1000;
            At(grpUp, progressBar, 656, 57, 380, 22);

            lblStatus = new Label();
            lblStatus.Text = "就绪";
            lblStatus.ForeColor = Color.DimGray;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            At(grpUp, lblStatus, 12, 90, 1000, 22);

            // ==================== 日志输出 ====================
            GroupBox grpLog = new GroupBox();
            grpLog.Text = "日志输出";
            grpLog.Location = new Point(8, 314);
            grpLog.Size = new Size(1088, 326);
            Controls.Add(grpLog);

            At(grpLog, MkLabel("编码:"), 12, 26, 40, 20);
            cmbEncoding = MkCombo();
            cmbEncoding.Items.AddRange(new object[]
            {
                "UTF-8", "GBK/GB2312", "GB18030", "ASCII",
                "Unicode (UTF-16 LE)", "Unicode (UTF-16 BE)", "ISO-8859-1"
            });
            cmbEncoding.SelectedIndex = 0;
            At(grpLog, cmbEncoding, 52, 22, 150, 24);

            At(grpLog, MkLabel("显示:"), 210, 26, 40, 20);
            cmbDisplay = MkCombo();
            cmbDisplay.Items.AddRange(new object[] { "文本", "HEX", "HEX+文本" });
            cmbDisplay.SelectedIndex = 0;
            At(grpLog, cmbDisplay, 250, 22, 96, 24);

            chkAutoScroll = MkCheck("自动滚动");
            chkAutoScroll.Checked = true;
            At(grpLog, chkAutoScroll, 356, 25, 84, 22);

            chkTimestamp = MkCheck("时间戳");
            chkTimestamp.Checked = true;
            At(grpLog, chkTimestamp, 444, 25, 80, 22);

            btnClearLog = MkButton("清空日志", BtnClearLog_Click);
            At(grpLog, btnClearLog, 532, 23, 86, 26);

            btnSaveLog = MkButton("保存日志...", BtnSaveLog_Click);
            At(grpLog, btnSaveLog, 626, 23, 92, 26);

            rtbLog = new RichTextBox();
            rtbLog.ReadOnly = true;
            rtbLog.BackColor = Color.White;
            rtbLog.Font = new Font("Consolas", 9.5F);
            rtbLog.DetectUrls = false;
            rtbLog.WordWrap = false;
            At(grpLog, rtbLog, 12, 56, 1050, 252);
            // 唯一跟随窗口伸缩的控件: 拉大窗口时日志区跟着变大
            rtbLog.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;

            ResumeLayout(true);
        }

        // ---------------- 布局辅助 ----------------

        /// <summary>固定坐标摆放控件(尺寸写死, 不拉伸)</summary>
        private static void At(Control parent, Control c, int x, int y, int w, int h)
        {
            c.Location = new Point(x, y);
            c.Size = new Size(w, h);
            c.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            parent.Controls.Add(c);
        }

        private static Label MkLabel(string text)
        {
            Label lb = new Label();
            lb.Text = text;
            lb.AutoSize = false;
            lb.TextAlign = ContentAlignment.MiddleLeft;
            return lb;
        }

        private static ComboBox MkCombo()
        {
            ComboBox cb = new ComboBox();
            cb.DropDownStyle = ComboBoxStyle.DropDownList;
            return cb;
        }

        private static Button MkButton(string text, EventHandler onClick)
        {
            Button bt = new Button();
            bt.Text = text;
            bt.Click += onClick;
            return bt;
        }

        private static CheckBox MkCheck(string text)
        {
            CheckBox ck = new CheckBox();
            ck.Text = text;
            ck.AutoSize = false;
            ck.TextAlign = ContentAlignment.MiddleLeft;
            return ck;
        }

        // ==================================================================
        //  初始化
        // ==================================================================

        private void InitDefaults()
        {
            cmbBaud.Items.AddRange(new object[]
            {
                "1200", "2400", "4800", "9600", "19200", "38400",
                "57600", "115200", "230400", "460800", "921600", "1000000", "2000000"
            });
            cmbBaud.Text = "115200";

            cmbDataBits.Items.AddRange(new object[] { 5, 6, 7, 8 });
            cmbDataBits.SelectedItem = 8;

            cmbParity.Items.AddRange(new object[] { Parity.None, Parity.Odd, Parity.Even, Parity.Mark, Parity.Space });
            cmbParity.SelectedItem = Parity.None;

            cmbStopBits.Items.AddRange(new object[] { StopBits.One, StopBits.Two });
            cmbStopBits.SelectedItem = StopBits.One;

            cmbHandshake.Items.AddRange(new object[]
            {
                Handshake.None, Handshake.XOnXOff, Handshake.RequestToSend, Handshake.RequestToSendXOnXOff
            });
            cmbHandshake.SelectedItem = Handshake.None;

            AppendLog("SYS", "上位机就绪。打开串口 → 点\"浏览...\"选择固件文件 → 开始升级。", Color.Navy);
            AppendLog("SYS", "时序: 设备进 Boot 后 30 秒内可升级(发 'C' 1 秒/次)；上位机握手后立即发 Block 0，逐块等 ACK，EOT 双发后回空 Block 0。", Color.Gray);
        }

        private void ScanPorts()
        {
            string current = cmbPort.SelectedItem as string;
            cmbPort.Items.Clear();
            string[] ports = SerialPort.GetPortNames();
            Array.Sort(ports, StringComparer.OrdinalIgnoreCase);
            foreach (string p in ports) cmbPort.Items.Add(p);

            if (cmbPort.Items.Count > 0)
            {
                int idx = current == null ? -1 : cmbPort.Items.IndexOf(current);
                cmbPort.SelectedIndex = idx >= 0 ? idx : 0;
            }
            AppendLog("SYS", "检测到 " + cmbPort.Items.Count + " 个串口: " +
                (cmbPort.Items.Count == 0 ? "(无)" : PortsToString()), Color.Gray);
        }

        private string PortsToString()
        {
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < cmbPort.Items.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                sb.Append(cmbPort.Items[i]);
            }
            return sb.ToString();
        }

        // ==================================================================
        //  串口打开 / 关闭
        // ==================================================================

        private void BtnRefresh_Click(object sender, EventArgs e)
        {
            ScanPorts();
        }

        private void BtnOpen_Click(object sender, EventArgs e)
        {
            try
            {
                if (_serial != null && _serial.IsOpen)
                {
                    CloseSerial();
                    return;
                }

                if (cmbPort.SelectedItem == null)
                {
                    AppendLog("SYS", "请先选择串口(可点击\"刷新\"重新检测)", Color.OrangeRed);
                    return;
                }

                int baud;
                if (!int.TryParse(cmbBaud.Text.Trim(), out baud) || baud <= 0)
                {
                    AppendLog("SYS", "波特率无效: " + cmbBaud.Text, Color.OrangeRed);
                    return;
                }

                _serial = new SerialPort(
                    cmbPort.SelectedItem.ToString(),
                    baud,
                    (Parity)cmbParity.SelectedItem,
                    (int)cmbDataBits.SelectedItem,
                    (StopBits)cmbStopBits.SelectedItem);

                _serial.Handshake = (Handshake)cmbHandshake.SelectedItem;
                _serial.DtrEnable = chkDtr.Checked;
                _serial.RtsEnable = chkRts.Checked;
                _serial.ReadBufferSize = 1024 * 1024;
                _serial.WriteBufferSize = 1024 * 1024;
                _serial.ReadTimeout = 500;
                _serial.WriteTimeout = 2000;
                _serial.DataReceived += Serial_DataReceived;
                _serial.ErrorReceived += Serial_ErrorReceived;
                _serial.Open();

                _pendingHandshake = 0; // 新连接, 清掉旧的握手记录

                btnOpen.Text = "关闭串口";
                lblPortState.Text = "● 已连接 " + _serial.PortName;
                lblPortState.ForeColor = Color.ForestGreen;
                AppendLog("SYS", string.Format("串口已打开: {0}  {1}-{2}{3}{4}  流控={5}",
                    _serial.PortName, baud, (int)cmbDataBits.SelectedItem,
                    ParityMark((Parity)cmbParity.SelectedItem), StopMark((StopBits)cmbStopBits.SelectedItem),
                    _serial.Handshake), Color.ForestGreen);
            }
            catch (Exception ex)
            {
                AppendLog("SYS", "打开串口失败: " + ex.Message, Color.OrangeRed);
            }
        }

        private static string ParityMark(Parity p)
        {
            switch (p)
            {
                case Parity.None: return "N";
                case Parity.Even: return "E";
                case Parity.Odd: return "O";
                case Parity.Mark: return "M";
                case Parity.Space: return "S";
                default: return "N";
            }
        }

        private static string StopMark(StopBits s)
        {
            return s == StopBits.Two ? "2" : "1";
        }

        private void CloseSerial()
        {
            if (_serial == null) return;
            try
            {
                if (_serial.IsOpen) _serial.Close();
            }
            catch { }
            try { _serial.Dispose(); } catch { }
            _serial = null;
            _pendingHandshake = 0;

            btnOpen.Text = "打开串口";
            lblPortState.Text = "● 未连接";
            lblPortState.ForeColor = Color.Gray;
            AppendLog("SYS", "串口已关闭", Color.Gray);
        }

        private void ChkDtr_CheckedChanged(object sender, EventArgs e)
        {
            if (_serial != null && _serial.IsOpen)
            {
                try { _serial.DtrEnable = chkDtr.Checked; } catch { }
                AppendLog("SYS", "DTR = " + (chkDtr.Checked ? "ON" : "OFF"), Color.DimGray);
            }
        }

        private void ChkRts_CheckedChanged(object sender, EventArgs e)
        {
            if (_serial != null && _serial.IsOpen)
            {
                try { _serial.RtsEnable = chkRts.Checked; } catch { }
                AppendLog("SYS", "RTS = " + (chkRts.Checked ? "ON" : "OFF"), Color.DimGray);
            }
        }

        private void Serial_DataReceived(object sender, SerialDataReceivedEventArgs e)
        {
            if (_transferring) return; // 传输期间由 YMODEM 引擎消费字节
            try
            {
                SerialPort sp = (SerialPort)sender;
                int n = sp.BytesToRead;
                if (n <= 0) return;
                byte[] buf = new byte[n];
                int read = sp.Read(buf, 0, n);
                if (read > 0)
                {
                    NoteHandshake(buf, read);   // 记录设备发来的 'C'/NAK, 升级时立即可用
                    AppendReceived(buf, read);
                }
            }
            catch (Exception ex)
            {
                AppendLog("SYS", "接收数据出错: " + ex.Message, Color.OrangeRed);
            }
        }

        /// <summary>记录最近一次收到的 YMODEM 握手字节('C' 或 NAK)</summary>
        private void NoteHandshake(byte[] buf, int len)
        {
            for (int i = 0; i < len; i++)
            {
                byte b = buf[i];
                if (b == YmodemSender.CRC_CHAR || b == YmodemSender.NAK)
                {
                    bool isNew = (_pendingHandshake != b);
                    _pendingHandshake = b;
                    _pendingHandshakeTicks = DateTime.UtcNow.Ticks;
                    if (isNew)
                        AppendLog("SYS", "检测到设备握手字节 0x" + b.ToString("X2") +
                            " (" + (b == YmodemSender.CRC_CHAR ? "'C' CRC模式" : "NAK 校验和模式") +
                            ")，点\"开始升级\"即可传输", Color.DarkGreen);
                    return;
                }
            }
        }

        /// <summary>提供给 YMODEM 引擎: 之前已捕获但尚未消费的握手字节(60 秒内有效)</summary>
        private byte? GetHandshakeHint()
        {
            byte b = _pendingHandshake;
            if (b == 0) return null;
            _pendingHandshake = 0;

            long ageTicks = DateTime.UtcNow.Ticks - _pendingHandshakeTicks;
            if (ageTicks > TimeSpan.FromSeconds(60).Ticks) return null;
            return b;
        }

        private void Serial_ErrorReceived(object sender, SerialErrorReceivedEventArgs e)
        {
            AppendLog("SYS", "串口事件: " + e.EventType, Color.OrangeRed);
        }

        // ==================================================================
        //  文件选择
        // ==================================================================

        private void BtnBrowse_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog ofd = new OpenFileDialog())
            {
                ofd.Title = "选择固件文件";
                ofd.Filter = "固件文件 (*.bin;*.hex;*.img;*.s19;*.mot)|*.bin;*.hex;*.img;*.s19;*.mot|所有文件 (*.*)|*.*";
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    txtFile.Text = ofd.FileName;
                    UpdateFileInfo();
                }
            }
        }

        private void UpdateFileInfo()
        {
            string path = txtFile.Text.Trim();
            if (path.Length == 0)
            {
                lblFileInfo.Text = "未选择文件";
                lblFileInfo.ForeColor = Color.DimGray;
                return;
            }
            if (!File.Exists(path))
            {
                lblFileInfo.Text = "文件不存在";
                lblFileInfo.ForeColor = Color.OrangeRed;
                return;
            }
            try
            {
                FileInfo fi = new FileInfo(path);
                string md5 = FileUtil.ComputeMd5(path);
                lblFileInfo.Text = string.Format("{0}  |  MD5: {1}", FileUtil.FormatSize(fi.Length), md5);
                lblFileInfo.ForeColor = Color.DimGray;
            }
            catch (Exception ex)
            {
                lblFileInfo.Text = "读取文件失败: " + ex.Message;
                lblFileInfo.ForeColor = Color.OrangeRed;
            }
        }

        // ==================================================================
        //  命令发送
        // ==================================================================

        private byte[] BuildCommand()
        {
            string text = txtCmd.Text;
            if (cmbCmdMode.SelectedIndex == 1) // 文本
                return GetLogEncoding().GetBytes(text);
            return HexUtil.ParseHex(text);
        }

        private void BtnSendCmd_Click(object sender, EventArgs e)
        {
            if (_serial == null || !_serial.IsOpen)
            {
                AppendLog("SYS", "串口未打开", Color.OrangeRed);
                return;
            }
            try
            {
                byte[] cmd = BuildCommand();
                if (cmd.Length == 0)
                {
                    AppendLog("SYS", "命令为空", Color.OrangeRed);
                    return;
                }
                _serial.Write(cmd, 0, cmd.Length);
                AppendLog("TX", HexOrText(cmd, cmd.Length), Color.RoyalBlue);
            }
            catch (Exception ex)
            {
                AppendLog("SYS", "发送命令失败: " + ex.Message, Color.OrangeRed);
            }
        }

        // ==================================================================
        //  升级流程
        // ==================================================================

        private async void BtnStart_Click(object sender, EventArgs e)
        {
            if (_transferring) return;

            if (_serial == null || !_serial.IsOpen)
            {
                AppendLog("SYS", "请先打开串口", Color.OrangeRed);
                return;
            }

            string path = txtFile.Text.Trim();
            if (path.Length == 0 || !File.Exists(path))
            {
                AppendLog("SYS", "请先选择有效的固件文件(点\"浏览...\"按钮)", Color.OrangeRed);
                return;
            }

            if (chkSendCmd.Checked)
            {
                try
                {
                    byte[] cmd = BuildCommand();
                    if (cmd.Length > 0)
                    {
                        AppendLog("SYS", "发送进入 Bootloader 命令...", Color.Navy);
                        _serial.Write(cmd, 0, cmd.Length);
                        AppendLog("TX", HexOrText(cmd, cmd.Length), Color.RoyalBlue);
                    }
                    int delay = (int)numCmdDelay.Value;
                    if (delay > 0)
                    {
                        AppendLog("SYS", "等待 " + delay + " ms 后开始升级...", Color.Navy);
                        await Task.Delay(delay);
                    }
                }
                catch (Exception ex)
                {
                    AppendLog("SYS", "发送 Bootloader 命令失败: " + ex.Message, Color.OrangeRed);
                    return;
                }
            }

            _transferring = true;
            SetUiBusy(true);
            progressBar.Value = 0;
            lblStatus.Text = "握手中...";
            _progressStartUtc = DateTime.UtcNow;

            YmodemSender ym = new YmodemSender(_serial);
            ym.PacketSize = (int)cmbPacketSize.SelectedItem;
            ym.HostActive = (cmbMode.SelectedIndex == 0);
            ym.SendEndOfBatchPacket = chkEndPacket.Checked;
            ym.MaxRetries = 10;
            ym.HandshakeTimeoutMs = 30000;
            ym.HandshakeAttempts = 10;
            ym.HandshakeIntervalMs = 800;
            ym.AckTimeoutMs = 3000;
            ym.HandshakeByteHint = GetHandshakeHint;   // 兼容设备提前发过 'C' 的场景
            ym.Log += Ym_Log;
            ym.ProgressChanged += Ym_Progress;
            _sender = ym;

            try
            {
                await Task.Run(() => ym.SendFile(path));
                AppendLog("SYS", "升级完成 ✓", Color.ForestGreen);
                lblStatus.Text = "升级完成";
                progressBar.Value = progressBar.Maximum;
            }
            catch (OperationCanceledException)
            {
                AppendLog("SYS", "升级已被用户取消", Color.OrangeRed);
                lblStatus.Text = "已取消";
            }
            catch (Exception ex)
            {
                AppendLog("SYS", "升级失败: " + ex.Message, Color.OrangeRed);
                lblStatus.Text = "升级失败: " + ex.Message;
            }
            finally
            {
                ym.Log -= Ym_Log;
                ym.ProgressChanged -= Ym_Progress;
                _sender = null;
                _transferring = false;
                SetUiBusy(false);
            }
        }

        private void BtnCancel_Click(object sender, EventArgs e)
        {
            if (_sender != null)
            {
                AppendLog("SYS", "请求取消升级 (发送 CAN)...", Color.OrangeRed);
                _sender.Cancel();
            }
        }

        private void Ym_Log(object sender, YmodemLogEventArgs e)
        {
            AppendLog("YMODEM", e.Message, e.IsError ? Color.OrangeRed : Color.Black);
        }

        private void Ym_Progress(object sender, YmodemProgressEventArgs e)
        {
            RunOnUiThread(() =>
            {
                double pct = e.TotalBytes > 0 ? (e.SentBytes * 100.0 / e.TotalBytes) : 0;
                progressBar.Value = Math.Max(0, Math.Min(progressBar.Maximum, (int)(pct * 10)));
                TimeSpan elapsed = DateTime.UtcNow - _progressStartUtc;
                double speed = elapsed.TotalSeconds > 0.01 ? e.SentBytes / 1024.0 / elapsed.TotalSeconds : 0;
                lblStatus.Text = string.Format("{0}  {1} / {2} ({3:F1}%)  {4:F1} KB/s  用时 {5:F0}s",
                    e.Stage,
                    FileUtil.FormatSize(e.SentBytes),
                    FileUtil.FormatSize(e.TotalBytes),
                    pct, speed, elapsed.TotalSeconds);
            });
        }

        private void SetUiBusy(bool busy)
        {
            RunOnUiThread(() =>
            {
                btnStart.Enabled = !busy;
                btnCancel.Enabled = busy;
                btnOpen.Enabled = !busy;
                btnRefresh.Enabled = !busy;
                cmbPort.Enabled = !busy;
                cmbMode.Enabled = !busy;
                txtFile.Enabled = !busy;
                btnBrowse.Enabled = !busy;
                cmbPacketSize.Enabled = !busy;
            });
        }

        // ==================================================================
        //  日志
        // ==================================================================

        private Encoding GetLogEncoding()
        {
            string name = cmbEncoding.SelectedItem as string ?? "UTF-8";
            try
            {
                switch (name)
                {
                    case "UTF-8": return new UTF8Encoding(false);
                    case "GBK/GB2312": return Encoding.GetEncoding("GB2312");
                    case "GB18030": return Encoding.GetEncoding("GB18030");
                    case "ASCII": return Encoding.ASCII;
                    case "Unicode (UTF-16 LE)": return Encoding.Unicode;
                    case "Unicode (UTF-16 BE)": return Encoding.BigEndianUnicode;
                    case "ISO-8859-1": return Encoding.GetEncoding("ISO-8859-1");
                    default: return new UTF8Encoding(false);
                }
            }
            catch
            {
                return new UTF8Encoding(false);
            }
        }

        private string HexOrText(byte[] buf, int len)
        {
            string mode = cmbDisplay.SelectedItem as string ?? "文本";
            if (mode == "HEX") return HexUtil.ToHex(buf, 0, len);
            if (mode == "HEX+文本")
                return HexUtil.ToHex(buf, 0, len) + "  |  " + Sanitize(GetLogEncoding().GetString(buf, 0, len));
            return Sanitize(GetLogEncoding().GetString(buf, 0, len));
        }

        private static string Sanitize(string s)
        {
            if (s == null) return string.Empty;
            return s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t").Replace("\0", "\\0");
        }

        private void AppendReceived(byte[] buf, int len)
        {
            const int maxChunk = 1024;
            int show = Math.Min(len, maxChunk);
            string text = HexOrText(buf, show);
            if (len > show) text += " ...(截断)";
            AppendLog("RX", text, Color.DarkGreen);
        }

        private void AppendLog(string tag, string text, Color color)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string, string, Color>(AppendLog), tag, text, color); } catch { }
                return;
            }

            StringBuilder sb = new StringBuilder();
            if (chkTimestamp.Checked)
                sb.Append('[').Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append("] ");
            sb.Append('[').Append(tag).Append("] ").Append(text).Append('\n');

            rtbLog.SelectionStart = rtbLog.TextLength;
            rtbLog.SelectionLength = 0;
            rtbLog.SelectionColor = color;
            rtbLog.AppendText(sb.ToString());
            rtbLog.SelectionColor = rtbLog.ForeColor;

            if (chkAutoScroll.Checked)
            {
                rtbLog.SelectionStart = rtbLog.TextLength;
                rtbLog.ScrollToCaret();
            }
        }

        private void BtnClearLog_Click(object sender, EventArgs e)
        {
            rtbLog.Clear();
            AppendLog("SYS", "日志已清空", Color.Gray);
        }

        private void BtnSaveLog_Click(object sender, EventArgs e)
        {
            using (SaveFileDialog sfd = new SaveFileDialog())
            {
                sfd.Title = "保存日志";
                sfd.Filter = "文本文件 (*.txt)|*.txt|所有文件 (*.*)|*.*";
                sfd.FileName = "ymodem_log_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
                if (sfd.ShowDialog(this) == DialogResult.OK)
                {
                    try
                    {
                        File.WriteAllText(sfd.FileName, rtbLog.Text, new UTF8Encoding(true));
                        AppendLog("SYS", "日志已保存: " + sfd.FileName, Color.ForestGreen);
                    }
                    catch (Exception ex)
                    {
                        AppendLog("SYS", "保存日志失败: " + ex.Message, Color.OrangeRed);
                    }
                }
            }
        }

        private void RunOnUiThread(Action action)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(action); } catch { }
                return;
            }
            action();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (_transferring)
            {
                DialogResult r = MessageBox.Show(this, "升级仍在进行中，确定要退出吗？", "确认退出",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.No)
                {
                    if (_sender != null) _sender.Cancel();
                }
                else
                {
                    e.Cancel = true;
                    return;
                }
            }
            CloseSerial();
            base.OnFormClosing(e);
        }
    }
}
