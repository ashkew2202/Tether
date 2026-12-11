// Per-file hash chain (shared contract):
//   h0 = SHA256(UTF8("TETHER-v1|" + filename)); h_n = SHA256(h_{n-1} raw 32 bytes || block_n)
using System;
using System.Security.Cryptography;
using System.Text;

namespace Tether.Data
{
    public sealed class HashChain
    {
        byte[] _h;
        public int N { get; private set; }
        public string Filename { get; }

        public HashChain(string filename)
        {
            Filename = filename;
            using var sha = SHA256.Create();
            _h = sha.ComputeHash(Encoding.UTF8.GetBytes("TETHER-v1|" + filename));
        }

        public string Hex => ToHex(_h);

        public string Update(byte[] block) => Update(block, 0, block?.Length ?? 0);

        public string Update(byte[] block, int offset, int count)
        {
            var buf = new byte[32 + count];
            Buffer.BlockCopy(_h, 0, buf, 0, 32);
            if (count > 0) Buffer.BlockCopy(block, offset, buf, 32, count);
            using var sha = SHA256.Create();
            _h = sha.ComputeHash(buf);
            N++;
            return Hex;
        }

        public static string ToHex(byte[] b)
        {
            var sb = new StringBuilder(b.Length * 2);
            foreach (var x in b) sb.Append(x.ToString("x2"));
            return sb.ToString();
        }
    }
}
