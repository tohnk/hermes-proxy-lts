using System;
using System.Collections.Generic;
using System.Text;

namespace Framework.IO
{
    public class SocketBuffer
    {
        byte[] _storage;
        int _wpos;

        public SocketBuffer(int initialSize = 0)
        {
            if (initialSize < 0)
                throw new ArgumentOutOfRangeException(nameof(initialSize));

            _storage = new byte[initialSize];
        }

        public void Resize(int bytes)
        {
            if (bytes < 0)
                throw new ArgumentOutOfRangeException(nameof(bytes));

            _storage = new byte[bytes];
            _wpos = 0;
        }

        public byte[] GetData()
        {
            return _storage;
        }

        public void Write(byte[] data, int index, int size)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (index < 0 || size < 0 || index > data.Length - size)
                throw new ArgumentOutOfRangeException(nameof(size));
            if (size > _storage.Length - _wpos)
                throw new ArgumentOutOfRangeException(nameof(size), "Write exceeds remaining buffer space.");

            Buffer.BlockCopy(data, index, _storage, _wpos, size);
            _wpos += size;
        }

        public int GetRemainingSpace() { return _storage.Length - _wpos; }

        public void Reset()
        {
            _wpos = 0;
        }
    }
}
