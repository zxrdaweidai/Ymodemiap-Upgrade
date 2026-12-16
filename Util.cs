using System;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace YmodemIapTool.Util
{
    /// <summary>HEX 相关工具</summary>
    public static class HexUtil
    {
        /// <summary>字节数组 -> "AA BB CC"</summary>
        public static string ToHex(byte[] data, int offset, int len)
        {
            if (data == null || len <= 0) return string.Empty;
            StringBuilder sb = new StringBuilder(len * 3);
            for (int i = 0; i < len; i++)
            {
                if (i > 0) sb.Append(' ');
                sb.Append(data[offset + i].ToString("X2"));
            }
            return sb.ToString();
        }

        public static string ToHex(byte[] data)
        {
            return data == null ? string.Empty : ToHex(data, 0, data.Length);
        }

        /// <summary>
        /// 解析 HEX 字符串，允许空格、逗号、0x 前缀等分隔符。
        /// 例如: "AA 55 01", "0xAA,0x55,0x01", "AA5501"
        /// </summary>
        public static byte[] ParseHex(string text)
        {
            if (text == null) return new byte[0];
            StringBuilder clean = new StringBuilder();
            string lowered = text.ToLowerInvariant();
            int i = 0;
            while (i < lowered.Length)
            {
                char c = lowered[i];
                if (c == '0' && i + 1 < lowered.Length && lowered[i + 1] == 'x')
                {
                    i += 2;
                    continue;
                }
                if (Uri.IsHexDigit(c)) clean.Append(c);
                else if (char.IsWhiteSpace(c) || c == ',' || c == ';' || c == '-' || c == ':') { }
                else throw new FormatException("非法 HEX 字符: '" + c + "'");
                i++;
            }

            if (clean.Length == 0) return new byte[0];
            if (clean.Length % 2 != 0) throw new FormatException("HEX 有效字符个数必须为偶数");

            string s = clean.ToString();
            byte[] buf = new byte[s.Length / 2];
            for (int k = 0; k < buf.Length; k++)
                buf[k] = byte.Parse(s.Substring(k * 2, 2), NumberStyles.HexNumber);
            return buf;
        }
    }

    /// <summary>文件校验工具</summary>
    public static class FileUtil
    {
        public static string ComputeMd5(string path)
        {
            using (MD5 md5 = MD5.Create())
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] hash = md5.ComputeHash(fs);
                return HexUtil.ToHex(hash).Replace(" ", string.Empty).ToLowerInvariant();
            }
        }

        /// <summary>字节数 -> 人类可读</summary>
        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("F2") + " KB";
            double mb = kb / 1024.0;
            return mb.ToString("F2") + " MB";
        }
    }
}
