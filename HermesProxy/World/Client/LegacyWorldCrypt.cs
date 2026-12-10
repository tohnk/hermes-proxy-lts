using System;
using System.Linq;
using System.Security.Cryptography;

namespace HermesProxy.World.Client
{
    public interface LegacyWorldCrypt
    {
        public void Initialize(byte[] sessionKey);
        public void Decrypt(byte[] data, int len);
        public void Encrypt(byte[] data, int len);

    }
    public class VanillaWorldCrypt : LegacyWorldCrypt
    {
        public const uint CRYPTED_SEND_LEN = 6;
        public const uint CRYPTED_RECV_LEN = 4;

        private readonly object _sync = new();

        public void Initialize(byte[] sessionKey)
        {
            ArgumentNullException.ThrowIfNull(sessionKey);
            if (sessionKey.Length == 0 || sessionKey.Length > byte.MaxValue)
                throw new ArgumentException($"Session key length must be between 1 and {byte.MaxValue} bytes.", nameof(sessionKey));

            lock (_sync)
            {
                m_key = sessionKey.ToArray();
                m_send_i = m_send_j = m_recv_i = m_recv_j = 0;
                m_isInitialized = true;
            }
        }

        public void Decrypt(byte[] data, int len)
        {
            lock (_sync)
            {
                if (!m_isInitialized)
                    return;

                if (len < CRYPTED_RECV_LEN)
                    return;

                ArgumentNullException.ThrowIfNull(data);
                if (data.Length < CRYPTED_RECV_LEN)
                    throw new ArgumentException($"Buffer must be at least {CRYPTED_RECV_LEN} bytes.", nameof(data));

                byte keyLen = (byte)m_key.Length;
                for (byte t = 0; t < CRYPTED_RECV_LEN; t++)
                {
                    m_recv_i %= keyLen;
                    byte x = (byte)((data[t] - m_recv_j) ^ m_key[m_recv_i]);
                    ++m_recv_i;
                    m_recv_j = data[t];
                    data[t] = x;
                }
            }
        }

        public void Encrypt(byte[] data, int len)
        {
            lock (_sync)
            {
                if (!m_isInitialized)
                    return;

                if (len < CRYPTED_SEND_LEN)
                    return;

                ArgumentNullException.ThrowIfNull(data);
                if (data.Length < CRYPTED_SEND_LEN)
                    throw new ArgumentException($"Buffer must be at least {CRYPTED_SEND_LEN} bytes.", nameof(data));

                byte keyLen = (byte)m_key.Length;
                for (byte t = 0; t < CRYPTED_SEND_LEN; t++)
                {
                    m_send_i %= keyLen;
                    byte x = (byte)((data[t] ^ m_key[m_send_i]) + m_send_j);
                    ++m_send_i;
                    data[t] = m_send_j = x;
                }
            }
        }

        byte[] m_key;
        byte m_send_i, m_send_j, m_recv_i, m_recv_j;
        bool m_isInitialized;
    }

    public class TbcWorldCrypt : LegacyWorldCrypt
    {
        public const uint CRYPTED_SEND_LEN = 6;
        public const uint CRYPTED_RECV_LEN = 4;

        private static readonly byte[] RecvSeed = { 0x38, 0xA7, 0x83, 0x15, 0xF8, 0x92, 0x25, 0x30, 0x71, 0x98, 0x67, 0xB1, 0x8C, 0x4, 0xE2, 0xAA };
        private readonly object _sync = new();

        public void Initialize(byte[] sessionKey)
        {
            ArgumentNullException.ThrowIfNull(sessionKey);
            if (sessionKey.Length == 0)
                throw new ArgumentException("Session key must not be empty.", nameof(sessionKey));

            // Protocol-mandated TBC 2.4.3 header key derivation uses HMAC-SHA1.
#pragma warning disable CA5350
            byte[] derivedKey = HMACSHA1.HashData(RecvSeed, sessionKey);
#pragma warning restore CA5350

            lock (_sync)
            {
                m_key = derivedKey;
                m_send_i = m_send_j = m_recv_i = m_recv_j = 0;
                m_isInitialized = true;
            }
        }

        public void Decrypt(byte[] data, int len)
        {
            lock (_sync)
            {
                if (!m_isInitialized)
                    return;

                if (len < CRYPTED_RECV_LEN)
                    return;

                ArgumentNullException.ThrowIfNull(data);
                if (data.Length < CRYPTED_RECV_LEN)
                    throw new ArgumentException($"Buffer must be at least {CRYPTED_RECV_LEN} bytes.", nameof(data));

                byte keyLen = (byte)m_key.Length;
                for (byte t = 0; t < CRYPTED_RECV_LEN; t++)
                {
                    m_recv_i %= keyLen;
                    byte x = (byte)((data[t] - m_recv_j) ^ m_key[m_recv_i]);
                    ++m_recv_i;
                    m_recv_j = data[t];
                    data[t] = x;
                }
            }
        }

        public void Encrypt(byte[] data, int len)
        {
            lock (_sync)
            {
                if (!m_isInitialized)
                    return;

                if (len < CRYPTED_SEND_LEN)
                    return;

                ArgumentNullException.ThrowIfNull(data);
                if (data.Length < CRYPTED_SEND_LEN)
                    throw new ArgumentException($"Buffer must be at least {CRYPTED_SEND_LEN} bytes.", nameof(data));

                byte keyLen = (byte)m_key.Length;
                for (byte t = 0; t < CRYPTED_SEND_LEN; t++)
                {
                    m_send_i %= keyLen;
                    byte x = (byte)((data[t] ^ m_key[m_send_i]) + m_send_j);
                    ++m_send_i;
                    data[t] = m_send_j = x;
                }
            }
        }

        byte[] m_key;
        byte m_send_i, m_send_j, m_recv_i, m_recv_j;
        bool m_isInitialized;
    }
}
