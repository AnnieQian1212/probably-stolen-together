using System;
using System.Text;

namespace ProbablyStolenTogether.Net
{
    /// <summary>消息序列化用的写入器：小端字节序，字符串为 UTF-8 + ushort 长度前缀。可重复使用（Reset）。</summary>
    public sealed class NetWriter
    {
        private byte[] _buf = new byte[256];
        private int _len;

        public byte[] Data => _buf;
        public int Length => _len;

        public void Reset() => _len = 0;

        private void Ensure(int extra)
        {
            if (_len + extra <= _buf.Length) return;
            int size = _buf.Length * 2;
            while (size < _len + extra) size *= 2;
            Array.Resize(ref _buf, size);
        }

        public void Put(byte v) { Ensure(1); _buf[_len++] = v; }
        public void Put(bool v) => Put(v ? (byte)1 : (byte)0);

        public void Put(ushort v)
        {
            Ensure(2);
            _buf[_len++] = (byte)v;
            _buf[_len++] = (byte)(v >> 8);
        }

        public void Put(int v) => Put(unchecked((uint)v));

        public void Put(uint v)
        {
            Ensure(4);
            _buf[_len++] = (byte)v;
            _buf[_len++] = (byte)(v >> 8);
            _buf[_len++] = (byte)(v >> 16);
            _buf[_len++] = (byte)(v >> 24);
        }

        public void Put(ulong v)
        {
            Put((uint)v);
            Put((uint)(v >> 32));
        }

        public void Put(long v) => Put(unchecked((ulong)v));
        public void Put(float v) => Put(BitConverter.ToInt32(BitConverter.GetBytes(v), 0));
        public void Put(double v) => Put(BitConverter.DoubleToInt64Bits(v));

        public void Put(string s)
        {
            s = s ?? "";
            int byteCount = Encoding.UTF8.GetByteCount(s);
            if (byteCount > ushort.MaxValue)
            {
                // 截断到 ushort 能表示的长度（按字符截，避免截出半个 UTF-8 字符）
                while (byteCount > ushort.MaxValue) { s = s.Substring(0, s.Length * 3 / 4); byteCount = Encoding.UTF8.GetByteCount(s); }
            }
            Put((ushort)byteCount);
            Ensure(byteCount);
            Encoding.UTF8.GetBytes(s, 0, s.Length, _buf, _len);
            _len += byteCount;
        }

        public void PutBytes(byte[] data, int offset, int count)
        {
            Put(count);
            Ensure(count);
            Buffer.BlockCopy(data, offset, _buf, _len, count);
            _len += count;
        }
    }

    /// <summary>和 <see cref="NetWriter"/> 对应的读取器。读越界会抛 <see cref="FormatException"/>。</summary>
    public sealed class NetReader
    {
        private readonly byte[] _buf;
        private readonly int _end;
        private int _pos;

        public NetReader(byte[] data, int offset, int length)
        {
            _buf = data;
            _pos = offset;
            _end = offset + length;
        }

        public int AvailableBytes => _end - _pos;

        private void Need(int n)
        {
            if (_pos + n > _end) throw new FormatException("消息长度不足");
        }

        public byte GetByte() { Need(1); return _buf[_pos++]; }
        public bool GetBool() => GetByte() != 0;

        public ushort GetUShort()
        {
            Need(2);
            ushort v = (ushort)(_buf[_pos] | (_buf[_pos + 1] << 8));
            _pos += 2;
            return v;
        }

        public uint GetUInt()
        {
            Need(4);
            uint v = (uint)(_buf[_pos] | (_buf[_pos + 1] << 8) | (_buf[_pos + 2] << 16) | (_buf[_pos + 3] << 24));
            _pos += 4;
            return v;
        }

        public int GetInt() => unchecked((int)GetUInt());

        public ulong GetULong()
        {
            ulong lo = GetUInt();
            ulong hi = GetUInt();
            return lo | (hi << 32);
        }

        public long GetLong() => unchecked((long)GetULong());
        public float GetFloat() => BitConverter.ToSingle(BitConverter.GetBytes(GetInt()), 0);
        public double GetDouble() => BitConverter.Int64BitsToDouble(GetLong());

        public string GetString()
        {
            int n = GetUShort();
            Need(n);
            string s = Encoding.UTF8.GetString(_buf, _pos, n);
            _pos += n;
            return s;
        }

        public byte[] GetBytes()
        {
            int n = GetInt();
            if (n < 0) throw new FormatException("字节数组长度为负");
            Need(n);
            var arr = new byte[n];
            Buffer.BlockCopy(_buf, _pos, arr, 0, n);
            _pos += n;
            return arr;
        }
    }
}
