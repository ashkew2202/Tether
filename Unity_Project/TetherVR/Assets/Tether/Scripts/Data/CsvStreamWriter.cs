// One CSV stream on disk. Rows are queued from the main thread; a background thread appends them
// as one block per flush interval (header inside block 1), fsyncs, extends the hash chain and
// reports the chain entry. Nothing is ever rewritten: a crash leaves every flushed block intact.
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Tether.Data
{
    public readonly struct FileSummary
    {
        public readonly long Rows, Bytes;
        public readonly string Sha256, ChainFinal;
        public readonly int ChainBlocks;
        public readonly double? FirstT, LastT;

        public FileSummary(long rows, long bytes, string sha, int blocks, string final, double? first, double? last)
        {
            Rows = rows; Bytes = bytes; Sha256 = sha; ChainBlocks = blocks; ChainFinal = final; FirstT = first; LastT = last;
        }
    }

    public sealed class CsvStreamWriter : IDisposable
    {
        /// <summary>(file name, chain block number n, total bytes so far, chain hash hex). Raised on the flush thread.</summary>
        public delegate void ChainHandler(string file, int n, long bytes, string hash);

        public string Path { get; }
        public string FileName { get; }

        readonly string _header;
        readonly ChainHandler _onChain;
        readonly ConcurrentQueue<string> _queue = new();
        readonly HashChain _chain;
        readonly IncrementalHash _sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        readonly object _flushLock = new();
        readonly FileStream _fs;
        readonly Thread _thread;
        readonly AutoResetEvent _wake = new(false);
        readonly TimeSpan _interval;
        volatile bool _closing;

        bool _firstBlock = true;
        long _rows, _bytes;
        double? _firstT, _lastT;
        readonly object _statLock = new();
        FileSummary? _summary;

        /// <param name="flushInterval">Background flush period; zero or negative = flush only when <see cref="Flush"/> is called (tests).</param>
        public CsvStreamWriter(string path, string header, ChainHandler onChain = null, TimeSpan? flushInterval = null)
        {
            Path = path;
            FileName = System.IO.Path.GetFileName(path);
            _header = header.EndsWith("\n") ? header : header + "\n";
            _onChain = onChain;
            _chain = new HashChain(FileName);
            _fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            _interval = flushInterval ?? TimeSpan.FromSeconds(1.0);
            if (_interval > TimeSpan.Zero)
            {
                _thread = new Thread(Loop) { IsBackground = true, Name = "Tether " + FileName };
                _thread.Start();
            }
        }

        /// <summary>Queue one data row (no line ending). Thread-safe. <paramref name="t"/> is its t_unity.</summary>
        public void Append(string row, double t)
        {
            if (_summary.HasValue) return;
            _queue.Enqueue(row);
            lock (_statLock)
            {
                _rows++;
                _firstT ??= t;
                _lastT = t;
            }
        }

        void Loop()
        {
            while (!_closing)
            {
                _wake.WaitOne(_interval);
                if (_closing) break;
                try { Flush(); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }
        }

        /// <summary>Write everything queued as one block. Returns false when there was nothing to write.</summary>
        public bool Flush()
        {
            lock (_flushLock)
            {
                if (_queue.IsEmpty && !_firstBlock) return false;
                var sb = new StringBuilder();
                if (_firstBlock) sb.Append(_header);
                while (_queue.TryDequeue(out var line)) sb.Append(line).Append('\n');
                var block = Encoding.UTF8.GetBytes(sb.ToString());
                _fs.Write(block, 0, block.Length);
                _fs.Flush(true);
                _firstBlock = false;
                _bytes += block.Length;
                _sha.AppendData(block);
                var hash = _chain.Update(block);
                _onChain?.Invoke(FileName, _chain.N, _bytes, hash);
                return true;
            }
        }

        public FileSummary Close()
        {
            if (_summary.HasValue) return _summary.Value;
            _closing = true;
            _wake.Set();
            _thread?.Join(5000);
            Flush();
            lock (_flushLock)
            {
                _fs.Dispose();
                lock (_statLock)
                    _summary = new FileSummary(_rows, _bytes, HashChain.ToHex(_sha.GetHashAndReset()), _chain.N, _chain.Hex,
                        _firstT, _lastT);
            }
            return _summary.Value;
        }

        public void Dispose() => Close();
    }
}
