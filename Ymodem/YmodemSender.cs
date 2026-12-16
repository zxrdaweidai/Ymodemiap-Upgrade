using System;
using System.IO;
using System.IO.Ports;
using System.Text;

namespace YmodemIapTool.Ymodem
{
    /// <summary>YMODEM 传输过程日志</summary>
    public class YmodemLogEventArgs : EventArgs
    {
        public string Message { get; private set; }
        public bool IsError { get; private set; }

        public YmodemLogEventArgs(string message, bool isError)
        {
            Message = message;
            IsError = isError;
        }
    }

    /// <summary>YMODEM 传输进度</summary>
    public class YmodemProgressEventArgs : EventArgs
    {
        public long SentBytes { get; private set; }
        public long TotalBytes { get; private set; }
        public string Stage { get; private set; }

        public YmodemProgressEventArgs(long sentBytes, long totalBytes, string stage)
        {
            SentBytes = sentBytes;
            TotalBytes = totalBytes;
            Stage = stage;
        }
    }

    /// <summary>
    /// YMODEM 发送端(上位机侧)实现，用于串口 IAP / Bootloader 固件下载。
    ///
    /// 支持两种握手时序:
    ///   A. 上位机主动(默认): 上位机先发 'C' → 设备应答(ACK/'C'/NAK) → Block0 → 数据块 → EOT
    ///   B. 设备主动: 等待设备发 'C'(CRC) 或 NAK(校验和) → Block0 → 数据块 → EOT
    ///
    /// 数据分块: 128 或 1024 字节/块, 末块不足补 0x1A; 每块等 ACK, NAK/超时自动重传。
    /// </summary>
    public class YmodemSender
    {
        // ---- 协议常量 ----
        public const byte SOH = 0x01;   // 128 字节包头
        public const byte STX = 0x02;   // 1024 字节包头
        public const byte EOT = 0x04;   // 传输结束
        public const byte ACK = 0x06;   // 确认
        public const byte NAK = 0x15;   // 否认
        public const byte CAN = 0x18;   // 取消
        public const byte CRC_CHAR = 0x43; // 'C' 握手/请求 CRC 模式
        public const byte PAD = 0x1A;   // 填充字节 SUB

        private readonly SerialPort _port;
        private volatile bool _cancel;
        private int _ignoredC;

        /// <summary>数据包大小: 128 或 1024，默认 1024</summary>
        public int PacketSize { get; set; }

        /// <summary>单包最大重传次数</summary>
        public int MaxRetries { get; set; }

        /// <summary>等待设备主动握手超时, 毫秒</summary>
        public int HandshakeTimeoutMs { get; set; }

        /// <summary>等待单字节应答超时, 毫秒</summary>
        public int AckTimeoutMs { get; set; }

        /// <summary>上位机主动模式: 发送 'C' 的最大次数</summary>
        public int HandshakeAttempts { get; set; }

        /// <summary>上位机主动模式: 每次发 'C' 后的等待时间, 毫秒</summary>
        public int HandshakeIntervalMs { get; set; }

        /// <summary>上位机主动模式(先发 'C')；false = 设备主动(等设备发 'C'/NAK)</summary>
        public bool HostActive { get; set; }

        /// <summary>EOT 之后是否再发一个空 Block0 结束批次(标准 YMODEM)；很多 IAP 设备不需要</summary>
        public bool SendEndOfBatchPacket { get; set; }

        /// <summary>
        /// 可选: 返回之前已捕获但尚未消费的握手字节('C' 或 NAK)，
        /// 用于“设备在点开始之前就已经发过 C”的场景；无可用数据时返回 null。
        /// </summary>
        public Func<byte?> HandshakeByteHint { get; set; }

        public event EventHandler<YmodemLogEventArgs> Log;
        public event EventHandler<YmodemProgressEventArgs> ProgressChanged;

        public YmodemSender(SerialPort port)
        {
            if (port == null) throw new ArgumentNullException("port");
            _port = port;
            PacketSize = 1024;
            MaxRetries = 10;
            HandshakeTimeoutMs = 30000;
            AckTimeoutMs = 3000;
            HandshakeAttempts = 10;
            HandshakeIntervalMs = 800;
            HostActive = true;
            SendEndOfBatchPacket = true;   // 设备端(双 EOT 约定)在第2个 EOT 后等空 Block0
        }

        /// <summary>请求取消(会向接收端发送 CAN)</summary>
        public void Cancel()
        {
            _cancel = true;
            try
            {
                if (_port != null && _port.IsOpen)
                {
                    byte[] can = new byte[] { CAN, CAN };
                    _port.Write(can, 0, can.Length);
                }
            }
            catch
            {
                // 取消阶段的发送失败不影响主流程
            }
        }

        // ------------------------------------------------------------------
        //  主流程
        // ------------------------------------------------------------------

        /// <summary>同步发送文件(请在工作线程中调用)</summary>
        public void SendFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath)) throw new ArgumentNullException("filePath");
            if (!File.Exists(filePath)) throw new FileNotFoundException("固件文件不存在", filePath);
            if (!_port.IsOpen) throw new InvalidOperationException("串口未打开");
            if (PacketSize != 128 && PacketSize != 1024)
                throw new ArgumentException("PacketSize 只能为 128 或 1024");

            _cancel = false;
            _ignoredC = 0;

            FileInfo fi = new FileInfo(filePath);
            long total = fi.Length;
            int totalBlocks = (int)((total + PacketSize - 1) / PacketSize);
            if (totalBlocks == 0) totalBlocks = 1;

            RaiseLog("=== YMODEM 开始升级 ===");
            RaiseLog(string.Format("文件: {0}  大小: {1} 字节  包长: {2}  共 {3} 块",
                fi.Name, total, PacketSize, totalBlocks));
            RaiseLog("升级模式: " + (HostActive ? "上位机主动 (先发 'C')" : "设备主动 (等待设备 'C'/NAK)"));

            // 1. 握手
            byte start;
            if (HostActive) start = HostActiveHandshake();
            else start = WaitForDeviceHandshake();

            bool useCrc = (start != NAK);
            RaiseLog(useCrc ? "握手完成，使用 CRC-16 校验模式" : "握手完成，使用传统校验和模式");

            // 握手完成后清掉缓冲区残留字节, 避免旧数据干扰后续 ACK 解析
            try { _port.DiscardInBuffer(); } catch { }

            // 2. Block0: 文件名 + 文件长度(先按标准 128 字节, 不被接受则改 1024 字节)
            byte[] header128 = BuildHeaderPayload(fi.Name, total, 128);
            RaiseLog("发送 Block 0 (文件信息: " + fi.Name + " / " + total + " 字节)...");
            try
            {
                SendPacket(0x00, header128, 128, useCrc, 128, 5, true);
            }
            catch (Exception ex)
            {
                if (_cancel) throw; // 用户取消时直接抛出, 不做降级重试
                RaiseLog("128 字节 Block 0 未被确认(" + ex.Message + ")，改用 1024 字节 Block 0 重试", true);
                byte[] header1024 = BuildHeaderPayload(fi.Name, total, 1024);
                SendPacket(0x00, header1024, 1024, useCrc, 1024, MaxRetries, true);
            }
            RaiseLog("Block 0 已确认，开始传输数据...");

            // 3. 数据块(逐块发送, 逐块等 ACK)
            byte[] chunk = new byte[PacketSize];
            long sent = 0;
            int blockIndex = 1;
            int ymodemBlockNo = 1;
            using (FileStream fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                int read;
                while ((read = fs.Read(chunk, 0, chunk.Length)) > 0)
                {
                    ThrowIfCanceled();
                    byte blk = (byte)(ymodemBlockNo & 0xFF);
                    RaiseLog(string.Format("发送块 {0}/{1} ({2} 字节{3}) [Block 0x{4:X2}]",
                        blockIndex, totalBlocks, read,
                        read < PacketSize ? "，补 0x1A 至 " + PacketSize : string.Empty, blk));

                    SendPacket(blk, chunk, read, useCrc, PacketSize, MaxRetries, false);

                    sent += read;
                    blockIndex++;
                    ymodemBlockNo++;
                    RaiseProgress(sent, total, string.Format("数据传输 块 {0}/{1}", blockIndex - 1, totalBlocks));
                }
            }
            RaiseProgress(total, total, "数据传输完成");
            RaiseLog(string.Format("全部 {0} 块发送完毕，共 {1} 字节", totalBlocks, sent));

            // 4. EOT (双 EOT 约定: 第1个 EOT 设备回 NAK, 第2个 EOT 设备回 ACK + 'C')
            RaiseLog("发送 EOT (0x04) [双 EOT 约定: 第 1 个 EOT 设备回 NAK]...");
            SendEot();

            // 5. 空 Block 0 结束批次(设备端在 ACK+'C' 后等待此包, 收到后再回 ACK)
            if (SendEndOfBatchPacket)
            {
                RaiseLog("发送结束包 (空 Block 0, 128 字节全 0)...");
                SendPacket(0x00, new byte[128], 128, useCrc, 128, MaxRetries, true);
            }

            RaiseLog("=== YMODEM 传输完成 ✓ ===");
        }

        // ------------------------------------------------------------------
        //  握手
        // ------------------------------------------------------------------

        /// <summary>上位机主动: 主动发 'C' 邀请设备, 设备应答 ACK/'C'/NAK 均视为握手成功</summary>
        private byte HostActiveHandshake()
        {
            int attempts = Math.Max(1, HandshakeAttempts);
            RaiseLog(string.Format("上位机主动握手: 发送 'C' (0x43)，最多 {0} 次，间隔 {1} ms", attempts, HandshakeIntervalMs));

            for (int i = 1; i <= attempts; i++)
            {
                ThrowIfCanceled();

                // 先看设备是不是已经主动就绪过(比如在点升级之前就发过 'C')
                byte? hinted = GetHint();
                if (hinted.HasValue)
                {
                    RaiseLog(string.Format("识别到设备此前已发送的握手字节 0x{0:X2}，直接开始传输", hinted.Value));
                    return hinted.Value;
                }

                try { _port.Write(new byte[] { CRC_CHAR }, 0, 1); } catch (Exception ex)
                {
                    throw new IOException("发送握手 'C' 失败: " + ex.Message);
                }
                RaiseLog("TX: 'C'  (第 " + i + "/" + attempts + " 次)");

                Response r = WaitForResponse(HandshakeIntervalMs, false);
                if (r == Response.Ack || r == Response.CrcChar || r == Response.Nak)
                {
                    RaiseLog("设备应答握手: " + Describe(r));
                    return (r == Response.Nak) ? NAK : CRC_CHAR;
                }
                if (r == Response.Cancel)
                    throw new InvalidOperationException("接收端取消传输(CAN)");
            }

            // 有些设备不回任何字节但已就绪, 再查一次缓冲区后直接继续
            byte? buffered = ScanBufferForHandshake();
            if (buffered.HasValue)
            {
                RaiseLog(string.Format("在串口缓冲区中发现握手字节 0x{0:X2}，开始传输", buffered.Value));
                return buffered.Value;
            }

            RaiseLog("设备未应答握手，尝试直接发送 Block 0 (若设备未就绪会在后续报错)", true);
            return CRC_CHAR;
        }

        /// <summary>设备主动: 等设备发 'C'(CRC) 或 NAK(校验和)，兼容提前发过握手的场景</summary>
        private byte WaitForDeviceHandshake()
        {
            RaiseLog("等待设备握手信号 ('C' = CRC 模式 / NAK = 校验和模式) ...");

            // (1) 界面空闲监听期间已捕获的握手字节
            byte? hinted = GetHint();
            if (hinted.HasValue)
            {
                RaiseLog(string.Format("识别到设备此前已发送的握手字节 0x{0:X2}，直接开始传输", hinted.Value));
                return hinted.Value;
            }

            // (2) 串口缓冲区中的历史数据
            byte? buffered = ScanBufferForHandshake();
            if (buffered.HasValue)
            {
                RaiseLog(string.Format("在串口缓冲区中发现握手字节 0x{0:X2}，直接开始传输", buffered.Value));
                return buffered.Value;
            }

            // (3) 等待新的握手字节
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(HandshakeTimeoutMs);
            while (DateTime.UtcNow < deadline)
            {
                ThrowIfCanceled();
                int b = TryReadByte(500);
                if (b < 0) continue;
                if (b == CRC_CHAR || b == NAK)
                {
                    RaiseLog("收到握手字节: 0x" + b.ToString("X2") + " (" + (char)b + ")");
                    return (byte)b;
                }
                if (b == ACK)
                {
                    RaiseLog("收到设备应答 ACK，视为握手成功");
                    return CRC_CHAR;
                }
                if (b == CAN)
                    RaiseLog("收到 CAN(0x18)，接收端可能要求中止", true);
                else
                    RaiseLog("收到未预期字节: 0x" + b.ToString("X2") + "，继续等待握手...");
            }
            throw new TimeoutException("等待握手超时: 设备未发送 'C' 或 NAK，请确认设备已进入 Bootloader/IAP 模式");
        }

        private byte? GetHint()
        {
            if (HandshakeByteHint == null) return null;
            return HandshakeByteHint();
        }

        /// <summary>读出缓冲区现有数据, 返回其中的握手字节('C'/NAK/ACK)；没有则返回 null</summary>
        private byte? ScanBufferForHandshake()
        {
            try
            {
                int n = _port.BytesToRead;
                if (n <= 0) return null;
                byte[] buf = new byte[n];
                int read = _port.Read(buf, 0, n);
                for (int i = 0; i < read; i++)
                {
                    if (buf[i] == CRC_CHAR || buf[i] == NAK || buf[i] == ACK) return buf[i];
                }
                return null;
            }
            catch (TimeoutException)
            {
                return null;
            }
        }

        // ------------------------------------------------------------------
        //  数据包
        // ------------------------------------------------------------------

        private void SendEot()
        {
            for (int attempt = 1; attempt <= 5; attempt++)
            {
                ThrowIfCanceled();
                _port.Write(new byte[] { EOT }, 0, 1);
                RaiseLog("TX: EOT (0x04)" + (attempt > 1 ? "  第 " + attempt + " 次" : string.Empty));

                // 设备端约定: 第 1 个 EOT → 回 NAK(要求重发); 第 2 个 EOT → 回 ACK + 'C'
                Response r = WaitForResponse(AckTimeoutMs, true);
                if (r == Response.Ack) return;
                if (r == Response.Cancel)
                    throw new InvalidOperationException("接收端取消传输(CAN)");
                if (r == Response.Nak)
                    RaiseLog("设备回 NAK(双 EOT 约定)，重发 EOT");
                else
                    RaiseLog("EOT 未被确认(" + Describe(r) + ")，重发 EOT", true);
            }
            throw new TimeoutException("EOT 应答失败，传输无法正常结束");
        }

        private void SendPacket(byte blockNo, byte[] data, int dataLen, bool useCrc, int packetSize,
            int maxRetries, bool acceptCrcCharAsAck)
        {
            byte[] packet = BuildPacket(blockNo, data, dataLen, useCrc, packetSize);

            for (int attempt = 1; attempt <= maxRetries; attempt++)
            {
                ThrowIfCanceled();

                string tag = (attempt == 1) ? string.Empty : "  (第 " + attempt + " 次重传)";
                RaiseLog("TX: Block 0x" + blockNo.ToString("X2") + " 帧长 " + packet.Length + tag +
                         "  头部: " + HexUtilShort(packet, 0, Math.Min(8, packet.Length)));

                _port.Write(packet, 0, packet.Length);

                Response r = WaitForResponse(AckTimeoutMs, !acceptCrcCharAsAck);
                if (r == Response.Ack) return;
                if (acceptCrcCharAsAck && r == Response.CrcChar)
                {
                    RaiseLog("收到 'C'，视为 Block 0 已被接受");
                    return;
                }
                if (r == Response.Cancel)
                    throw new InvalidOperationException("接收端取消传输(CAN)");

                if (r == Response.Nak)
                    RaiseLog("收到 NAK，Block 0x" + blockNo.ToString("X2") + " 重传", true);
                else
                    RaiseLog("Block 0x" + blockNo.ToString("X2") + " 应答超时，重传", true);

                try { _port.DiscardInBuffer(); } catch { }
            }

            throw new TimeoutException("Block 0x" + blockNo.ToString("X2") + " 重传 " + maxRetries + " 次仍失败");
        }

        private static byte[] BuildHeaderPayload(string fileName, long fileSize, int packetSize)
        {
            byte[] payload = new byte[packetSize];
            byte[] nameBytes = Encoding.ASCII.GetBytes(fileName ?? string.Empty);
            int nameLen = Math.Min(nameBytes.Length, packetSize - 12);
            Array.Copy(nameBytes, 0, payload, 0, nameLen);
            byte[] sizeBytes = Encoding.ASCII.GetBytes(fileSize.ToString());
            int sizeLen = Math.Min(sizeBytes.Length, packetSize - nameLen - 2);
            Array.Copy(sizeBytes, 0, payload, nameLen + 1, sizeLen);
            return payload;
        }

        private byte[] BuildPacket(byte blockNo, byte[] data, int dataLen, bool useCrc, int packetSize)
        {
            int packetLen = (packetSize == 128) ? 128 : 1024;
            byte[] packet = new byte[3 + packetLen + (useCrc ? 2 : 1)];
            packet[0] = (packetLen == 128) ? SOH : STX;
            packet[1] = blockNo;
            packet[2] = (byte)(0xFF - blockNo);

            // 数据 + 填充 0x1A
            int copyLen = Math.Min(dataLen, packetLen);
            if (copyLen > 0 && data != null)
                Array.Copy(data, 0, packet, 3, copyLen);
            for (int i = 3 + copyLen; i < 3 + packetLen; i++)
                packet[i] = PAD;

            if (useCrc)
            {
                ushort crc = Crc16Ccitt(packet, 3, packetLen);
                packet[3 + packetLen] = (byte)((crc >> 8) & 0xFF);
                packet[3 + packetLen + 1] = (byte)(crc & 0xFF);
            }
            else
            {
                byte sum = 0;
                for (int i = 0; i < packetLen; i++) sum = unchecked((byte)(sum + packet[3 + i]));
                packet[3 + packetLen] = sum;
            }
            return packet;
        }

        /// <summary>CRC-16/CCITT-FALSE: 多项式 0x1021, 初值 0x0000(标准 YMODEM)</summary>
        public static ushort Crc16Ccitt(byte[] data, int offset, int length)
        {
            ushort crc = 0x0000;
            for (int i = 0; i < length; i++)
            {
                crc ^= (ushort)(data[offset + i] << 8);
                for (int bit = 0; bit < 8; bit++)
                {
                    if ((crc & 0x8000) != 0)
                        crc = (ushort)((crc << 1) ^ 0x1021);
                    else
                        crc = (ushort)(crc << 1);
                }
            }
            return crc;
        }

        // ------------------------------------------------------------------
        //  底层 IO
        // ------------------------------------------------------------------

        private enum Response
        {
            Ack,
            Nak,
            Cancel,
            CrcChar,
            Timeout
        }

        private static string Describe(Response r)
        {
            switch (r)
            {
                case Response.Ack: return "ACK (0x06)";
                case Response.Nak: return "NAK (0x15)";
                case Response.Cancel: return "CAN (0x18)";
                case Response.CrcChar: return "'C' (0x43)";
                default: return "超时";
            }
        }

        /// <summary>等待应答; ignoreCrcChar=true 时忽略 'C'(避免被设备的提示字符误判为重传请求)</summary>
        private Response WaitForResponse(int timeoutMs, bool ignoreCrcChar)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (true)
            {
                int remain = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                if (remain <= 0) return Response.Timeout;

                int b = TryReadByte(Math.Min(remain, 200));
                if (b < 0) continue;

                if (b == ACK) return Response.Ack;
                if (b == NAK) return Response.Nak;
                if (b == CAN) return Response.Cancel;
                if (b == CRC_CHAR)
                {
                    if (ignoreCrcChar)
                    {
                        if (_ignoredC++ < 8) RaiseLog("忽略设备的 'C' 提示字符，继续等待 ACK");
                        continue;
                    }
                    return Response.CrcChar;
                }

                if (_ignoredC++ < 8) RaiseLog("忽略未预期字节 0x" + b.ToString("X2"));
            }
        }

        private int TryReadByte(int timeoutMs)
        {
            try
            {
                int old = _port.ReadTimeout;
                try
                {
                    _port.ReadTimeout = timeoutMs;
                    return _port.ReadByte();
                }
                finally
                {
                    _port.ReadTimeout = old;
                }
            }
            catch (TimeoutException)
            {
                return -1;
            }
        }

        private void ThrowIfCanceled()
        {
            if (_cancel) throw new OperationCanceledException("用户取消升级");
        }

        // ------------------------------------------------------------------
        //  事件
        // ------------------------------------------------------------------

        private void RaiseLog(string message)
        {
            RaiseLog(message, false);
        }

        private void RaiseLog(string message, bool isError)
        {
            EventHandler<YmodemLogEventArgs> h = Log;
            if (h != null) h(this, new YmodemLogEventArgs(message, isError));
        }

        private void RaiseProgress(long sent, long total, string stage)
        {
            EventHandler<YmodemProgressEventArgs> h = ProgressChanged;
            if (h != null) h(this, new YmodemProgressEventArgs(sent, total, stage));
        }

        private static string HexUtilShort(byte[] data, int offset, int len)
        {
            StringBuilder sb = new StringBuilder(len * 3);
            for (int i = 0; i < len; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(data[offset + i].ToString("X2"));
            }
            return sb.ToString();
        }
    }
}
