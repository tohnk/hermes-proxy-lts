using System;
using System.IO;
using System.Text;
using System.Threading;

namespace HermesProxy.World
{
    public class SniffFile : IDisposable
    {
        private static long _fileCounter;
        private readonly object _lock = new();
        private readonly BinaryWriter _fileWriter;
        private readonly ushort _gameVersion;
        private bool _headerWritten;
        private bool _closed;

        public string FilePath { get; }

        public SniffFile(string fileName, ushort build)
        {
            string dir = Path.GetFullPath("PacketsLog");
            Directory.CreateDirectory(dir);

            string safeName = SanitizeFileName(fileName);
            long seq = Interlocked.Increment(ref _fileCounter);
            string file = $"{safeName}_{build}_{Time.UnixTime}_{Environment.ProcessId}_{seq}.pkt";
            string path = Path.GetFullPath(Path.Combine(dir, file));

            string dirPrefix = dir.EndsWith(Path.DirectorySeparatorChar) ? dir : dir + Path.DirectorySeparatorChar;
            if (!path.StartsWith(dirPrefix, StringComparison.Ordinal))
                throw new InvalidOperationException("Resolved sniff file path escapes PacketsLog directory.");

            FilePath = path;
            _gameVersion = build;
            _fileWriter = new BinaryWriter(File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
            WriteHeader();
        }

        public static SniffFile EnsureCreated(ref SniffFile sniffFile, string fileName, ushort build)
        {
            var current = Volatile.Read(ref sniffFile);
            if (current != null)
                return current;

            var created = new SniffFile(fileName, build);
            var existing = Interlocked.CompareExchange(ref sniffFile, created, null);
            if (existing != null)
            {
                created.Dispose();
                try { File.Delete(created.FilePath); } catch { }
                return existing;
            }

            return created;
        }

        private static string SanitizeFileName(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName))
                return "sniff";

            var sb = new StringBuilder(fileName.Length);
            foreach (char c in fileName)
            {
                if (char.IsAsciiLetterOrDigit(c) || c == '_' || c == '-')
                    sb.Append(c);
            }

            return sb.Length > 0 ? sb.ToString() : "sniff";
        }

        public void WriteHeader()
        {
            lock (_lock)
            {
                if (_closed || _headerWritten)
                    return;

                _fileWriter.Write('P');
                _fileWriter.Write('K');
                _fileWriter.Write('T');
                ushort sniffVersion = 0x201;
                _fileWriter.Write(sniffVersion);
                _fileWriter.Write(_gameVersion);

                for (int i = 0; i < 40; i++)
                    _fileWriter.Write((byte)0);

                _headerWritten = true;
            }
        }

        public void WritePacket(uint opcode, bool isFromClient, byte[] data)
        {
            if (data == null)
                return;
            if (isFromClient && data.Length < 2)
                return;

            lock (_lock)
            {
                if (_closed)
                    return;

                byte direction = !isFromClient ? (byte)0xff : (byte)0x0;
                _fileWriter.Write(direction);

                uint unixtime = (uint)Time.UnixTime;
                _fileWriter.Write(unixtime);
                _fileWriter.Write(Environment.TickCount);

                if (isFromClient)
                {
                    uint packetSize = (uint)(data.Length - 2 + sizeof(uint));
                    _fileWriter.Write(packetSize);
                    _fileWriter.Write(opcode);
                    if (data.Length > 2)
                        _fileWriter.Write(data, 2, data.Length - 2);
                }
                else
                {
                    uint packetSize = (uint)data.Length + sizeof(ushort);
                    _fileWriter.Write(packetSize);
                    ushort opcode2 = (ushort)opcode;
                    _fileWriter.Write(opcode2);
                    _fileWriter.Write(data);
                }
            }
        }

        public void CloseFile()
        {
            Dispose();
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_closed)
                    return;

                _closed = true;
                _fileWriter.Dispose();
            }
        }
    }
}
