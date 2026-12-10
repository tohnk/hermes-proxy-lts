using System;
using System.Collections.Generic;
using System.Security.Cryptography;

namespace Framework.Cryptography
{
    public enum HashAlgorithm
    {
        SHA1,
    }

    public static class HashHelper
    {
        private delegate byte[] HashFunction(params byte[][] data);

        static Dictionary<HashAlgorithm, HashFunction> _hashFunctions;

        static HashHelper()
        {
            _hashFunctions = new Dictionary<HashAlgorithm, HashFunction>
            {
                [HashAlgorithm.SHA1] = SHA1Func
            };
        }

        /// <summary>
        /// Hash based on <see cref="HashAlgorithm"/> and provided <see cref="byte[][]"/> data.
        /// </summary>
        public static byte[] Hash(this HashAlgorithm algorithm, params byte[][] data) 
            => _hashFunctions[algorithm](data);

        static byte[] SHA1Func(params byte[][] data)
        {
            ArgumentNullException.ThrowIfNull(data);

            // Protocol-mandated legacy WoW SRP6 and auth proof use SHA-1.
#pragma warning disable CA5350
            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
#pragma warning restore CA5350
            foreach (var buffer in data)
            {
                ArgumentNullException.ThrowIfNull(buffer);
                hasher.AppendData(buffer);
            }

            return hasher.GetHashAndReset();
        }
    }
}
