using System;
using System.Buffers.Binary;

namespace Framework.Util
{
    public static class NetworkUtility
    {
        public static uint EndianConvert(uint value)
        {
            return BitConverter.IsLittleEndian ? BinaryPrimitives.ReverseEndianness(value) : value;
        }

        public static ushort EndianConvert(ushort value)
        {
            return BitConverter.IsLittleEndian ? BinaryPrimitives.ReverseEndianness(value) : value;
        }
    }
}
