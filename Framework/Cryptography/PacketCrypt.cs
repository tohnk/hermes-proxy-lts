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
using System.Security.Cryptography;

namespace Framework.Cryptography
{
    public sealed class WorldCrypt : IDisposable
    {
        public const int TagSize = 12;
        private const int NonceSize = 12;
        private const uint ServerNonceMagic = 0x52565253u; // "SRVR" little-endian
        private const uint ClientNonceMagic = 0x544E4C43u; // "CLNT" little-endian

        private readonly object _sync = new();
        private readonly bool _forceManaged;
        private IAesGcm12 _serverEncrypt;
        private IAesGcm12 _clientDecrypt;
        private ulong _clientCounter;
        private ulong _serverCounter;
        private bool _clientCounterExhausted;
        private bool _serverCounterExhausted;
        private bool _isInitialized;
        private bool _disposed;

        public static bool IsSupported => true;

        private static bool NativeAesGcmSupportsTagSize =>
            AesGcm.IsSupported &&
            AesGcm.TagByteSizes.MinSize <= TagSize &&
            AesGcm.TagByteSizes.MaxSize >= TagSize;

        public WorldCrypt() : this(false) { }

        internal WorldCrypt(bool forceManaged)
        {
            _forceManaged = forceManaged;
        }

        public bool IsInitialized
        {
            get
            {
                lock (_sync)
                    return _isInitialized && !_disposed;
            }
        }

        public void Initialize(byte[] key)
        {
            ArgumentNullException.ThrowIfNull(key);

            lock (_sync)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);

                if (_isInitialized)
                    throw new InvalidOperationException("PacketCrypt already initialized!");

                IAesGcm12 serverEncrypt = null;
                IAesGcm12 clientDecrypt = null;
                try
                {
                    serverEncrypt = CreateCipher(key);
                    clientDecrypt = CreateCipher(key);
                }
                catch
                {
                    serverEncrypt?.Dispose();
                    clientDecrypt?.Dispose();
                    throw;
                }

                _serverEncrypt = serverEncrypt;
                _clientDecrypt = clientDecrypt;
                _isInitialized = true;
            }
        }

        public bool Encrypt(ref byte[] data, ref byte[] tag)
        {
            lock (_sync)
            {
                if (_disposed || _serverCounterExhausted)
                    return false;

                if (_isInitialized)
                {
                    if (data == null || tag == null || tag.Length != TagSize)
                        return false;

                    Span<byte> nonce = stackalloc byte[NonceSize];
                    BinaryPrimitives.WriteUInt64LittleEndian(nonce, _serverCounter);
                    BinaryPrimitives.WriteUInt32LittleEndian(nonce.Slice(8), ServerNonceMagic);

                    try
                    {
                        _serverEncrypt.Encrypt(nonce, data, data, tag);
                    }
                    catch (CryptographicException)
                    {
                        return false;
                    }
                }

                if (_serverCounter == ulong.MaxValue)
                    _serverCounterExhausted = true;
                else
                    ++_serverCounter;

                return true;
            }
        }

        public bool Decrypt(byte[] data, byte[] tag)
        {
            lock (_sync)
            {
                if (_disposed || _clientCounterExhausted)
                    return false;

                if (_isInitialized)
                {
                    if (data == null || tag == null || tag.Length != TagSize)
                        return false;

                    Span<byte> nonce = stackalloc byte[NonceSize];
                    BinaryPrimitives.WriteUInt64LittleEndian(nonce, _clientCounter);
                    BinaryPrimitives.WriteUInt32LittleEndian(nonce.Slice(8), ClientNonceMagic);

                    try
                    {
                        _clientDecrypt.Decrypt(nonce, data, tag, data);
                    }
                    catch (CryptographicException)
                    {
                        return false;
                    }
                }

                if (_clientCounter == ulong.MaxValue)
                    _clientCounterExhausted = true;
                else
                    ++_clientCounter;

                return true;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed)
                    return;

                _disposed = true;
                _isInitialized = false;
                _serverEncrypt?.Dispose();
                _clientDecrypt?.Dispose();
                _serverEncrypt = null;
                _clientDecrypt = null;
            }
        }

        private IAesGcm12 CreateCipher(byte[] key)
        {
            if (!_forceManaged && NativeAesGcmSupportsTagSize)
                return new NativeAesGcm12(key);

            return new ManagedAesGcm12(key);
        }

        private interface IAesGcm12 : IDisposable
        {
            void Encrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, Span<byte> ciphertext, Span<byte> tag);
            void Decrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag, Span<byte> plaintext);
        }

        private sealed class NativeAesGcm12 : IAesGcm12
        {
            private readonly AesGcm _aesGcm;

            public NativeAesGcm12(byte[] key)
            {
                _aesGcm = new AesGcm(key, TagSize);
            }

            public void Encrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, Span<byte> ciphertext, Span<byte> tag) =>
                _aesGcm.Encrypt(nonce, plaintext, ciphertext, tag);

            public void Decrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag, Span<byte> plaintext) =>
                _aesGcm.Decrypt(nonce, ciphertext, tag, plaintext);

            public void Dispose() => _aesGcm.Dispose();
        }

        /// <summary>
        /// Portable NIST SP 800-38D AES-GCM with 12-byte nonce, 12-byte tag, and empty AAD.
        /// Used on platforms (e.g. macOS .NET 8+/10 CryptoKit) where native AesGcm only allows 16-byte tags.
        /// </summary>
        private sealed class ManagedAesGcm12 : IAesGcm12
        {
            private readonly Aes _aes;
            private readonly ulong _hHi;
            private readonly ulong _hLo;

            public ManagedAesGcm12(byte[] key)
            {
                if (key.Length != 16 && key.Length != 24 && key.Length != 32)
                    throw new CryptographicException("Specified key is not a valid size for AES-GCM.");

                _aes = Aes.Create();
                try
                {
                    _aes.Key = key;
                    Span<byte> zero = stackalloc byte[16];
                    Span<byte> h = stackalloc byte[16];
                    zero.Clear();
                    _aes.EncryptEcb(zero, h, PaddingMode.None);
                    _hHi = BinaryPrimitives.ReadUInt64BigEndian(h);
                    _hLo = BinaryPrimitives.ReadUInt64BigEndian(h.Slice(8));
                    CryptographicOperations.ZeroMemory(h);
                }
                catch
                {
                    _aes.Dispose();
                    throw;
                }
            }

            public void Encrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> plaintext, Span<byte> ciphertext, Span<byte> tag)
            {
                if (nonce.Length != NonceSize)
                    throw new ArgumentException("Nonce must be 12 bytes.", nameof(nonce));
                if (tag.Length != TagSize)
                    throw new ArgumentException("Tag must be 12 bytes.", nameof(tag));
                if (plaintext.Length != ciphertext.Length)
                    throw new ArgumentException("Plaintext and ciphertext lengths must match.", nameof(ciphertext));

                Span<byte> j0 = stackalloc byte[16];
                Span<byte> s0 = stackalloc byte[16];
                Span<byte> ghash = stackalloc byte[16];
                try
                {
                    nonce.CopyTo(j0);
                    BinaryPrimitives.WriteUInt32BigEndian(j0.Slice(12), 1u);
                    _aes.EncryptEcb(j0, s0, PaddingMode.None);

                    CtrTransform(nonce, plaintext, ciphertext);
                    ComputeGHash(ciphertext, ghash);

                    for (int i = 0; i < TagSize; i++)
                        tag[i] = (byte)(s0[i] ^ ghash[i]);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(j0);
                    CryptographicOperations.ZeroMemory(s0);
                    CryptographicOperations.ZeroMemory(ghash);
                }
            }

            public void Decrypt(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> ciphertext, ReadOnlySpan<byte> tag, Span<byte> plaintext)
            {
                if (nonce.Length != NonceSize)
                    throw new ArgumentException("Nonce must be 12 bytes.", nameof(nonce));
                if (tag.Length != TagSize)
                    throw new ArgumentException("Tag must be 12 bytes.", nameof(tag));
                if (ciphertext.Length != plaintext.Length)
                    throw new ArgumentException("Ciphertext and plaintext lengths must match.", nameof(plaintext));

                Span<byte> j0 = stackalloc byte[16];
                Span<byte> s0 = stackalloc byte[16];
                Span<byte> ghash = stackalloc byte[16];
                Span<byte> expectedTag = stackalloc byte[TagSize];
                try
                {
                    nonce.CopyTo(j0);
                    BinaryPrimitives.WriteUInt32BigEndian(j0.Slice(12), 1u);
                    _aes.EncryptEcb(j0, s0, PaddingMode.None);

                    ComputeGHash(ciphertext, ghash);
                    for (int i = 0; i < TagSize; i++)
                        expectedTag[i] = (byte)(s0[i] ^ ghash[i]);

                    if (!CryptographicOperations.FixedTimeEquals(expectedTag, tag))
                        throw new AuthenticationTagMismatchException();

                    CtrTransform(nonce, ciphertext, plaintext);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(j0);
                    CryptographicOperations.ZeroMemory(s0);
                    CryptographicOperations.ZeroMemory(ghash);
                    CryptographicOperations.ZeroMemory(expectedTag);
                }
            }

            private void CtrTransform(ReadOnlySpan<byte> nonce, ReadOnlySpan<byte> input, Span<byte> output)
            {
                Span<byte> counterBlock = stackalloc byte[16];
                Span<byte> keystream = stackalloc byte[16];
                try
                {
                    nonce.CopyTo(counterBlock);
                    uint counter = 2u;
                    int offset = 0;
                    while (offset < input.Length)
                    {
                        BinaryPrimitives.WriteUInt32BigEndian(counterBlock.Slice(12), counter);
                        _aes.EncryptEcb(counterBlock, keystream, PaddingMode.None);

                        int blockLen = Math.Min(16, input.Length - offset);
                        for (int i = 0; i < blockLen; i++)
                            output[offset + i] = (byte)(input[offset + i] ^ keystream[i]);

                        offset += blockLen;
                        counter++;
                    }
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(counterBlock);
                    CryptographicOperations.ZeroMemory(keystream);
                }
            }

            private void ComputeGHash(ReadOnlySpan<byte> ciphertext, Span<byte> output)
            {
                ulong xHi = 0;
                ulong xLo = 0;
                Span<byte> partial = stackalloc byte[16];

                int offset = 0;
                while (offset + 16 <= ciphertext.Length)
                {
                    xHi ^= BinaryPrimitives.ReadUInt64BigEndian(ciphertext.Slice(offset));
                    xLo ^= BinaryPrimitives.ReadUInt64BigEndian(ciphertext.Slice(offset + 8));
                    Gf128Mul(ref xHi, ref xLo, _hHi, _hLo);
                    offset += 16;
                }

                if (offset < ciphertext.Length)
                {
                    partial.Clear();
                    ciphertext.Slice(offset).CopyTo(partial);
                    xHi ^= BinaryPrimitives.ReadUInt64BigEndian(partial);
                    xLo ^= BinaryPrimitives.ReadUInt64BigEndian(partial.Slice(8));
                    Gf128Mul(ref xHi, ref xLo, _hHi, _hLo);
                }

                // Empty AAD: 64-bit big-endian bit-length of AAD (0) || 64-bit big-endian bit-length of C.
                xLo ^= (ulong)ciphertext.Length * 8ul;
                Gf128Mul(ref xHi, ref xLo, _hHi, _hLo);

                BinaryPrimitives.WriteUInt64BigEndian(output, xHi);
                BinaryPrimitives.WriteUInt64BigEndian(output.Slice(8), xLo);
            }

            private static void Gf128Mul(ref ulong xHi, ref ulong xLo, ulong yHi, ulong yLo)
            {
                ulong zHi = 0;
                ulong zLo = 0;
                ulong vHi = yHi;
                ulong vLo = yLo;

                for (int i = 0; i < 64; i++)
                {
                    ulong bit = (xHi >> (63 - i)) & 1ul;
                    ulong mask = 0ul - bit;
                    zHi ^= vHi & mask;
                    zLo ^= vLo & mask;

                    ulong lsb = vLo & 1ul;
                    vLo = (vLo >> 1) | (vHi << 63);
                    vHi = (vHi >> 1) ^ ((0ul - lsb) & 0xE100_0000_0000_0000ul);
                }

                for (int i = 0; i < 64; i++)
                {
                    ulong bit = (xLo >> (63 - i)) & 1ul;
                    ulong mask = 0ul - bit;
                    zHi ^= vHi & mask;
                    zLo ^= vLo & mask;

                    ulong lsb = vLo & 1ul;
                    vLo = (vLo >> 1) | (vHi << 63);
                    vHi = (vHi >> 1) ^ ((0ul - lsb) & 0xE100_0000_0000_0000ul);
                }

                xHi = zHi;
                xLo = zLo;
            }

            public void Dispose() => _aes.Dispose();
        }
    }
}
