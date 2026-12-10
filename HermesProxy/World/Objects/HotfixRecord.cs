using Framework.IO;
using HermesProxy.World.Enums;
using HermesProxy.World.Server.Packets;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace HermesProxy.World.Objects
{
    public class HotfixRecord
    {
        public uint HotfixId;
        public uint UniqueId;
        public DB2Hash TableHash;
        public uint RecordId;
        public HotfixStatus Status;
        public ByteBuffer HotfixContent = new();
        private byte[] _frozenContent;
        private readonly object _freezeLock = new();

        public byte[] GetContentBytes()
        {
            byte[] cached = System.Threading.Volatile.Read(ref _frozenContent);
            if (cached != null)
                return cached;

            lock (_freezeLock)
            {
                if (_frozenContent == null)
                    _frozenContent = HotfixContent != null ? HotfixContent.GetData() : Array.Empty<byte>();
                return _frozenContent;
            }
        }

        public uint GetContentSize()
        {
            return (uint)GetContentBytes().Length;
        }

        public void SetContent(ByteBuffer buffer)
        {
            byte[] bytes = buffer != null ? buffer.GetData() : Array.Empty<byte>();
            lock (_freezeLock)
            {
                HotfixContent = buffer ?? new ByteBuffer();
                _frozenContent = bytes;
            }
        }

        public void WriteAvailable(WorldPacket data)
        {
            data.WriteUInt32(HotfixId);
            data.WriteUInt32((uint)TableHash);
        }
        public void WriteConnect(WorldPacket data)
        {
            WriteConnect(data, GetContentSize());
        }
        public void WriteConnect(WorldPacket data, uint contentSize)
        {
            data.WriteUInt32(HotfixId);
            data.WriteUInt32(UniqueId);
            data.WriteUInt32((uint)TableHash);
            data.WriteUInt32(RecordId);
            data.WriteUInt32(contentSize);
            data.WriteBits((byte)Status, 3);
            data.FlushBits();
        }
    }
}
