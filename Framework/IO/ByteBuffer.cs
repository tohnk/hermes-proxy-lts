/*
 * Copyright (C) 2012-2020 CypherCore <http://github.com/CypherCore>
 * 
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
 * GNU General Public License for more details.
 *
 * You should have received a copy of the GNU General Public License
 * along with this program.  If not, see <http://www.gnu.org/licenses/>.
 */

using Framework.GameMath;
using System;
using System.IO;
using System.Text;

namespace Framework.IO
{
    public class ByteBuffer : IDisposable
    {
        public ByteBuffer()
        {
            writeStream = new BinaryWriter(new MemoryStream());
        }

        public ByteBuffer(byte[] data)
        {
            readStream = new BinaryReader(new MemoryStream(data));
        }

        public void Dispose()
        {
            if (writeStream != null)
                writeStream.Dispose();

            if (readStream != null)
                readStream.Dispose();
        }

        #region Read Methods
        public sbyte ReadInt8()
        {
            ResetBitPos();
            return readStream.ReadSByte();
        }

        public short ReadInt16()
        {
            ResetBitPos();
            return readStream.ReadInt16();
        }

        public int ReadInt32()
        {
            ResetBitPos();
            return readStream.ReadInt32();
        }

        public long ReadInt64()
        {
            ResetBitPos();
            return readStream.ReadInt64();
        }

        public byte ReadUInt8()
        {
            ResetBitPos();
            return readStream.ReadByte();
        }

        public ushort ReadUInt16()
        {
            ResetBitPos();
            return readStream.ReadUInt16();
        }

        public uint ReadUInt32()
        {
            ResetBitPos();
            return readStream.ReadUInt32();
        }

        public ulong ReadUInt64()
        {
            ResetBitPos();
            return readStream.ReadUInt64();
        }

        public float ReadFloat()
        {
            ResetBitPos();
            return readStream.ReadSingle();
        }

        public double ReadDouble()
        {
            ResetBitPos();
            return readStream.ReadDouble();
        }

        public T ReadByteEnum<T>() where T: Enum
        {
            return (T)(object) ReadUInt8();
        }

        public string ReadCString()
        {
            ResetBitPos();
            var bytes = new System.Collections.Generic.List<byte>();
            while (true)
            {
                byte b = readStream.ReadByte();
                if (b == 0)
                    break;
                bytes.Add(b);
            }

            return Encoding.UTF8.GetString(bytes.ToArray());
        }

        public string ReadString(uint length)
        {
            ResetBitPos();
            if (length == 0)
                return "";

            return Encoding.UTF8.GetString(ReadBytes(length));
        }

        public bool ReadBool()
        {
            ResetBitPos();
            return readStream.ReadBoolean();
        }

        public byte[] ReadBytes(uint count)
        {
            ResetBitPos();
            if (count == 0)
                return Array.Empty<byte>();

            Stream stream = readStream.BaseStream;
            long remaining = stream.Length - stream.Position;
            if (count > int.MaxValue || count > remaining)
                throw new EndOfStreamException($"Attempted to read {count} bytes with {Math.Max(0, remaining)} remaining.");

            byte[] result = readStream.ReadBytes((int)count);
            if (result.Length < (int)count)
                throw new EndOfStreamException($"Expected {count} bytes, read {result.Length}.");

            return result;
        }

        public void Skip(int count)
        {
            ResetBitPos();
            Stream stream = readStream.BaseStream;
            long newPos = stream.Position + count;
            if (newPos < 0 || newPos > stream.Length)
                throw new EndOfStreamException($"Cannot skip {count} bytes from position {stream.Position} in stream of length {stream.Length}.");

            stream.Position = newPos;
        }

        public bool CanRead()
        {
            Stream stream = GetCurrentStream();
            return stream.Position < stream.Length;
        }

        public long GetRemainingBytes()
        {
            Stream stream = GetCurrentStream();
            long remaining = stream.Length - stream.Position;
            return remaining > 0 ? remaining : 0;
        }

        public uint ReadPackedTime()
        {
            return (uint)Time.GetUnixTimeFromPackedTime(ReadUInt32());
        }

        public DateTime ReadTime()
        {
            return DateTimeOffset.FromUnixTimeSeconds(ReadUInt32()).DateTime;
        }

        public DateTime ReadTime64()
        {
            long seconds = unchecked((long)ReadUInt64());
            if (seconds < DateTimeOffset.MinValue.ToUnixTimeSeconds() || seconds > DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                return DateTime.UnixEpoch;

            return DateTimeOffset.FromUnixTimeSeconds(seconds).DateTime;
        }

        public Vector2 ReadVector2()
        {
            return new Vector2(ReadFloat(), ReadFloat());
        }

        public Vector3 ReadVector3()
        {
            return new Vector3(ReadFloat(), ReadFloat(), ReadFloat());
        }

        public Vector3 ReadPackedVector3()
        {
            int packed = ReadInt32();
            float x = ((packed & 0x7FF) << 21 >> 21) * 0.25f;
            float y = ((((packed >> 11) & 0x7FF) << 21) >> 21) * 0.25f;
            float z = ((packed >> 22 << 22) >> 22) * 0.25f;
            return new Vector3(x, y, z);
        }

        public Vector4 ReadVector4()
        {
            return new Vector4(ReadFloat(), ReadFloat(), ReadFloat(), ReadFloat());
        }

        public Quaternion ReadPackedQuaternion()
        {
            long packed = ReadInt64();
            return new Quaternion(packed);
        }

        public Quaternion ReadQuaternion()
        {
            return new Quaternion(ReadFloat(), ReadFloat(), ReadFloat(), ReadFloat());
        }

        //BitPacking
        public bool ReadBit()
        {
            if (_bitPosition == 8)
            {
                BitValue = ReadUInt8();
                _bitPosition = 0;
            }

            int returnValue = BitValue;
            BitValue = (byte)(2 * returnValue); // BitValue <<= 1;
            ++_bitPosition;

            return (returnValue >> 7) != 0;
        }

        public bool HasBit()
        {
            if (_bitPosition == 8)
            {
                BitValue = ReadUInt8();
                _bitPosition = 0;
            }

            int returnValue = BitValue;
            BitValue = (byte)(2 * returnValue);
            ++_bitPosition;

            return Convert.ToBoolean(returnValue >> 7);
        }

        public T ReadBits<T>(int bitCount)
        {
            if (bitCount < 0 || bitCount > 32)
                throw new ArgumentOutOfRangeException(nameof(bitCount), "Bit count must be between 0 and 32.");

            uint value = 0;

            for (var i = bitCount - 1; i >= 0; --i)
                if (HasBit())
                    value |= (1u << i);

            if (typeof(T) == typeof(int))
                return (T)(object)unchecked((int)value);
            if (typeof(T) == typeof(uint))
                return (T)(object)value;

            return (T)Convert.ChangeType(value, typeof(T));
        }
        #endregion

        #region Write Methods
        public void WriteInt8(sbyte data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteInt16(short data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteInt32(int data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteInt64(long data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteBool(bool data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteUInt8(byte data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteUInt16(ushort data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteUInt32(uint data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteUInt64(ulong data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteFloat(float data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        public void WriteDouble(double data)
        {
            FlushBits();
            writeStream.Write(data);
        }

        /// <summary>
        /// Writes a string to the packet with a null terminated (0)
        /// </summary>
        /// <param name="str"></param>
        public void WriteCString(string str)
        {
            if (string.IsNullOrEmpty(str))
            {
                WriteUInt8(0);
                return;
            }

            WriteString(str);
            WriteUInt8(0);
        }

        public void WriteString(string str)
        {
            FlushBits();
            if (str.IsEmpty())
                return;

            byte[] sBytes = Encoding.UTF8.GetBytes(str);
            WriteBytes(sBytes);
        }

        public void WriteBytes(byte[] data)
        {
            FlushBits();
            writeStream.Write(data, 0, data.Length);
        }

        public void WriteBytes(byte[] data, uint count)
        {
            ArgumentNullException.ThrowIfNull(data);
            if (count > (uint)data.Length)
                throw new ArgumentOutOfRangeException(nameof(count));

            FlushBits();
            writeStream.Write(data, 0, (int)count);
        }

        public void WriteBytes(ByteBuffer buffer)
        {
            WriteBytes(buffer.GetData());
        }

        public void WriteVector4(Vector4 pos)
        {
            WriteFloat(pos.X);
            WriteFloat(pos.Y);
            WriteFloat(pos.Z);
            WriteFloat(pos.W);
        }

        public void WriteVector3(Vector3 pos)
        {
            WriteFloat(pos.X);
            WriteFloat(pos.Y);
            WriteFloat(pos.Z);
        }

        public void WriteVector2(Vector2 pos)
        {
            WriteFloat(pos.X);
            WriteFloat(pos.Y);
        }

        public void WritePackXYZ(Vector3 pos)
        {
            static uint PackAxis(float value, uint mask)
            {
                if (!float.IsFinite(value))
                    return 0u;

                int quantized = (int)Math.Clamp(value / 0.25f, -1048576.0f, 1048575.0f);
                return unchecked((uint)quantized) & mask;
            }

            uint packed = 0;
            packed |= PackAxis(pos.X, 0x7FFu);
            packed |= PackAxis(pos.Y, 0x7FFu) << 11;
            packed |= PackAxis(pos.Z, 0x3FFu) << 22;
            WriteUInt32(packed);
        }

        public bool WriteBit(bool bit)
        {
            --_bitPosition;

            if (bit)
                BitValue |= (byte)(1 << _bitPosition);

            if (_bitPosition == 0)
            {
                writeStream.Write(BitValue);

                _bitPosition = 8;
                BitValue = 0;
            }
            return bit;
        }

        public void WriteBits(object bit, int count)
        {
            if (count < 0 || count > 32)
                throw new ArgumentOutOfRangeException(nameof(count), "Bit count must be between 0 and 32.");

            uint raw = bit is sbyte or short or int or long
                ? unchecked((uint)Convert.ToInt64(bit))
                : Convert.ToUInt32(bit);

            for (int i = count - 1; i >= 0; --i)
                WriteBit(((raw >> i) & 1) != 0);
        }

        public void WritePackedTime(long time)
        {
            WriteUInt32(Time.GetPackedTimeFromUnixTime(time));
        }

        public void WritePackedTime()
        {
            WriteUInt32(Time.GetPackedTimeFromDateTime(DateTime.Now));
        }

        public void WriteByteEnum<T>(T x) where T: Enum
        {
            WriteUInt8((byte)(object) x);
        }

        public void WriteUint32Enum<T>(T x) where T: Enum
        {
            WriteUInt32((uint)(object) x);
        }

        #endregion

        public bool HasUnfinishedBitPack()
        {
            return _bitPosition != 8;
        }

        public void FlushBits()
        {
            if (writeStream == null || _bitPosition == 8)
                return;

            writeStream.Write(BitValue);
            BitValue = 0;
            _bitPosition = 8;
        }

        public void ResetBitPos()
        {
            if (_bitPosition > 7)
                return;

            _bitPosition = 8;
            BitValue = 0;
        }

        public void ResetReadPos()
        {
            readStream.BaseStream.Position = 0;
            readStream.BaseStream.Seek(0, SeekOrigin.Begin);
            ResetBitPos();
        }

        public byte[] ReadToEnd()
        {
            Stream stream = GetCurrentStream();
            long remaining = stream.Length - stream.Position;
            if (remaining <= 0)
            {
                ResetBitPos();
                return Array.Empty<byte>();
            }

            return ReadBytes((uint)remaining);
        }

        public byte[] GetData()
        {
            if (writeStream != null)
                FlushBits();

            Stream stream = GetCurrentStream();

            var data = new byte[stream.Length];

            long pos = stream.Position;
            stream.Seek(0, SeekOrigin.Begin);
            stream.ReadExactly(data);
            stream.Seek(pos, SeekOrigin.Begin);
            return data;
        }

        public uint GetSize()
        {
            return (uint)GetCurrentStream().Length + (writeStream != null && HasUnfinishedBitPack() ? 1u : 0u);
        }

        public Stream GetCurrentStream()
        {
            if (writeStream != null)
                return writeStream.BaseStream;
            else
                return readStream.BaseStream;
        }

        public void Clear()
        {
            _bitPosition = 8;
            BitValue = 0;
            writeStream = new BinaryWriter(new MemoryStream());
        }

        byte _bitPosition = 8;
        byte BitValue;
        BinaryWriter writeStream;
        BinaryReader readStream;

        // Hex Printer from WPP
        // https://github.com/TrinityCore/WowPacketParser/blob/7edfda7e4daf9a5b9069083806a9a3c261dea8a7/WowPacketParser/Misc/Utilities.cs#L48
        public void DebugPrintHex()
        {
            const bool shortVersion = false;
            const int offset = 0;
            const bool noOffsetFirstLine = false;

            var data = GetData();
            
            var n = Environment.NewLine;

            var prefix = new string(' ', offset);

            var hexDump = new StringBuilder(noOffsetFirstLine ? "" : prefix);

            if (!shortVersion)
            {
                var header = "|-------------------------------------------------|---------------------------------|" + n +
                             "| 00 01 02 03 04 05 06 07 08 09 0A 0B 0C 0D 0E 0F | 0 1 2 3 4 5 6 7 8 9 A B C D E F |" + n +
                             "|-------------------------------------------------|---------------------------------|" + n;

                hexDump.Append(header);
            }

            for (var i = 0; i < data.Length; i += 16)
            {
                var text = new StringBuilder();
                var hex = new StringBuilder(i == 0 ? "" : prefix);

                if (!shortVersion)
                    hex.Append("| ");

                for (var j = 0; j < 16; j++)
                {
                    if (j + i < data.Length)
                    {
                        var val = data[j + i];
                        hex.Append(data[j + i].ToString("X2"));

                        if (!shortVersion)
                            hex.Append(" ");

                        if (val >= 32 && val <= 127)
                            text.Append((char)val);
                        else
                            text.Append(".");

                        if (!shortVersion)
                            text.Append(" ");
                    }
                    else
                    {
                        hex.Append(shortVersion ? "  " : "   ");
                        text.Append(shortVersion ? " " : "  ");
                    }
                }

                hex.Append(shortVersion ? "|" : "| ");
                hex.Append(text);
                if (!shortVersion)
                    hex.Append("|");
                hex.Append(n);
                hexDump.Append(hex);
            }

            if (!shortVersion)
                hexDump.Append("|-------------------------------------------------|---------------------------------|");

            Console.WriteLine(hexDump);
        }
    }
}
