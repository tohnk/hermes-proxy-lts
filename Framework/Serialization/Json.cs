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

using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Xml;

namespace Framework.Serialization
{
    public class Json
    {
        private const int MaxJsonPayloadBytes = 256 * 1024;
        private const int MaxItemsInObjectGraph = 4096;

        private static readonly XmlDictionaryReaderQuotas DefaultReaderQuotas = new()
        {
            MaxDepth = 32,
            MaxStringContentLength = 65536,
            MaxArrayLength = 4096,
            MaxBytesPerRead = 65536,
            MaxNameTableCharCount = 16384
        };

        private static readonly DataContractJsonSerializerSettings DefaultSerializerSettings = new()
        {
            MaxItemsInObjectGraph = MaxItemsInObjectGraph
        };

        public static string CreateString<T>(T dataObject)
        {
            return Encoding.UTF8.GetString(CreateArray(dataObject));
        }

        public static byte[] CreateArray<T>(T dataObject)
        {
            var serializer = new DataContractJsonSerializer(typeof(T), DefaultSerializerSettings);
            using var stream = new MemoryStream();

            serializer.WriteObject(stream, dataObject);

            return stream.ToArray();
        }

        public static T CreateObject<T>(Stream jsonData)
        {
            object obj = CreateObject(jsonData, typeof(T));
            return obj is T typed ? typed : default;
        }

        public static T CreateObject<T>(string jsonData, bool split = false)
        {
            if (!TryPrepareJsonBytes(jsonData, split, out byte[] bytes))
                return default;

            return CreateObject<T>(bytes);
        }

        public static T CreateObject<T>(byte[] jsonData)
        {
            if (jsonData == null || jsonData.Length == 0 || jsonData.Length > MaxJsonPayloadBytes)
                return default;

            using var ms = new MemoryStream(jsonData, writable: false);
            return CreateObject<T>(ms);
        }

        public static object CreateObject(Stream jsonData, Type type)
        {
            if (jsonData == null || type == null)
                return null;

            if (jsonData.CanSeek && (jsonData.Length - jsonData.Position > MaxJsonPayloadBytes || jsonData.Length - jsonData.Position <= 0))
                return null;

            try
            {
                var serializer = new DataContractJsonSerializer(type, DefaultSerializerSettings);
                using var reader = JsonReaderWriterFactory.CreateJsonReader(jsonData, Encoding.UTF8, DefaultReaderQuotas, onClose: null);
                return serializer.ReadObject(reader);
            }
            catch (Exception ex) when (ex is SerializationException or XmlException or FormatException or DecoderFallbackException)
            {
                return null;
            }
        }

        public static object CreateObject(string jsonData, Type type, bool split = false)
        {
            if (!TryPrepareJsonBytes(jsonData, split, out byte[] bytes))
                return null;

            return CreateObject(bytes, type);
        }

        public static object CreateObject(byte[] jsonData, Type type)
        {
            if (jsonData == null || jsonData.Length == 0 || jsonData.Length > MaxJsonPayloadBytes)
                return null;

            using var ms = new MemoryStream(jsonData, writable: false);
            return CreateObject(ms, type);
        }

        private static bool TryPrepareJsonBytes(string jsonData, bool split, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(jsonData))
                return false;

            string payload = jsonData;
            if (split)
            {
                int colonIndex = jsonData.IndexOf(':');
                if (colonIndex < 0 || colonIndex + 1 >= jsonData.Length)
                    return false;

                payload = jsonData.Substring(colonIndex + 1);
            }

            if (Encoding.UTF8.GetByteCount(payload) > MaxJsonPayloadBytes)
                return false;

            bytes = Encoding.UTF8.GetBytes(payload);
            return bytes.Length > 0;
        }

        // Used for protobuf json strings.
        public static byte[] Deflate<T>(string name, T data)
        {
            var jsonData = Encoding.UTF8.GetBytes(name + ":" + CreateString(data) + "\0");
            var compressedData = IO.ZLib.Compress(jsonData);

            byte[] lengthPrefix = new byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(lengthPrefix, jsonData.Length);
            return lengthPrefix.Combine(compressedData);
        }
    }
}
