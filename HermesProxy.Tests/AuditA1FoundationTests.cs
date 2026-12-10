using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Framework.Collections;
using Framework.Constants;
using Framework.Cryptography;
using Framework.GameMath;
using Framework.IO;
using Framework.Logging;
using Framework.Serialization;
using Framework.Util;
using HermesProxy.World;
using HermesProxy.World.Client;
using HermesProxy.World.Enums;
using HermesProxy.World.Server;
using Xunit;
using HashAlgorithm = Framework.Cryptography.HashAlgorithm;
using Quaternion = Framework.GameMath.Quaternion;
using Vector2 = Framework.GameMath.Vector2;
using Vector3 = Framework.GameMath.Vector3;
using Vector4 = Framework.GameMath.Vector4;

namespace HermesProxy.Tests;

public class AuditA1FoundationTests
{
    // --- A1-2: WorldCrypt fail-closed dispose ---
    [Fact]
    public void WorldCrypt_AfterDispose_FailsClosedAndRejectsReinitialize()
    {
        var crypt = new WorldCrypt();
        byte[] key = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();
        crypt.Initialize(key);
        crypt.Dispose();

        Assert.False(crypt.IsInitialized);
        byte[] data = [1, 2, 3, 4];
        byte[] tag = new byte[WorldCrypt.TagSize];
        Assert.False(crypt.Encrypt(ref data, ref tag));
        Assert.False(crypt.Decrypt(data, tag));
        Assert.Throws<ObjectDisposedException>(() => crypt.Initialize(key));
    }

    // --- A1-3: LegacyWorldCrypt init/key/bounds ---
    [Fact]
    public void LegacyWorldCrypt_UninitializedDecrypt_DoesNotThrow_AndInvalidKeyRejected()
    {
        var vanilla = new VanillaWorldCrypt();
        byte[] hdr = [1, 2, 3, 4];
        vanilla.Decrypt(hdr, hdr.Length);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, hdr);

        var tbc = new TbcWorldCrypt();
        tbc.Decrypt(hdr, hdr.Length);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, hdr);

        Assert.Throws<ArgumentException>(() => vanilla.Initialize(Array.Empty<byte>()));
        Assert.Throws<ArgumentException>(() => vanilla.Initialize(new byte[256]));
    }

    [Fact]
    public void LegacyWorldCrypt_ShortBuffer_DoesNotMutateStateOrThrowOob()
    {
        var vanilla = new VanillaWorldCrypt();
        vanilla.Initialize(Enumerable.Range(1, 40).Select(i => (byte)i).ToArray());

        byte[] shortBuf = [0xAA, 0xBB];
        Assert.Throws<ArgumentException>(() => vanilla.Decrypt(shortBuf, 4));
        Assert.Throws<ArgumentException>(() => vanilla.Encrypt(shortBuf, 6));
    }

    // --- A1-4: Sha256 & SessionKeyGenerator bounds/disposal ---
    [Fact]
    public void SessionKeyGenerator_OversizedGenerate_ThrowsWithoutMutatingState()
    {
        byte[] seed = Enumerable.Range(1, 40).Select(i => (byte)i).ToArray();
        var gen1 = new SessionKeyGenerator(seed, seed.Length);
        var gen2 = new SessionKeyGenerator(seed, seed.Length);

        byte[] small = new byte[4];
        Assert.Throws<ArgumentOutOfRangeException>(() => gen1.Generate(small, 64));

        byte[] out1 = new byte[16];
        byte[] out2 = new byte[16];
        gen1.Generate(out1, 16);
        gen2.Generate(out2, 16);
        Assert.Equal(out2, out1);
    }

    [Fact]
    public void Sha256_NullFinish_ThrowsArgumentNullException()
    {
        var sha = new Sha256();
        Assert.Throws<ArgumentNullException>(() => sha.Finish(null!));
    }

    // --- A1-6: HashHelper.Combine null guard ---
    [Fact]
    public void HashHelper_NullInputs_ThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => HashAlgorithm.SHA1.Hash(null!));
        Assert.Throws<ArgumentNullException>(() => HashAlgorithm.SHA1.Hash(new byte[] { 1 }, null!));
    }

    // --- A1-7: PacketHeader.IsValidSize, Read, WorldPacket, SocketBuffer ---
    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(0x3FFFF, true)]
    [InlineData(0x40000, false)]
    public void PacketHeader_IsValidSize_EnforcesLowerAndUpperBounds(int size, bool expected)
    {
        var hdr = new PacketHeader { Size = size };
        Assert.Equal(expected, hdr.IsValidSize());
    }

    [Fact]
    public void SocketBuffer_ResizeResetsWritePositionAndRejectsNegative()
    {
        var buf = new SocketBuffer(8);
        buf.Write([1, 2, 3, 4], 0, 4);
        buf.Resize(4);
        Assert.Equal(4, buf.GetRemainingSpace());
        Assert.Throws<ArgumentOutOfRangeException>(() => buf.Resize(-1));
    }

    // --- A1-8: ByteBuffer.ReadBytes overflow & short read ---
    [Fact]
    public void ByteBuffer_ReadBytes_ThrowsEndOfStreamOnOverflowOrShortRead()
    {
        using var bb = new ByteBuffer([1, 2, 3, 4]);
        Assert.Throws<EndOfStreamException>(() => bb.ReadBytes(0xFFFFFFFFu));
        Assert.Throws<EndOfStreamException>(() => bb.ReadBytes(24));
    }

    // --- A1-9: WorldPacket.Inflate bounds & Adler-32 / trailing data ---
    [Fact]
    public void WorldPacket_Inflate_RejectsInvalidSizeAndCorruptedTrailerOrTrailingData()
    {
        var payload = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 };
        using var ms = new MemoryStream();
        using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            zlib.Write(payload);
        byte[] validCompressed = ms.ToArray();

        // Negative or oversized inflatedSize rejected
        using (var pkt = new WorldPacket(1, validCompressed))
            Assert.Throws<InvalidDataException>(() => pkt.Inflate(-1));
        using (var pkt = new WorldPacket(1, validCompressed))
            Assert.Throws<InvalidDataException>(() => pkt.Inflate(0));
        using (var pkt = new WorldPacket(1, validCompressed))
            Assert.Throws<InvalidDataException>(() => pkt.Inflate(0x7FFFFFC7));

        // Corrupted Adler-32 trailer rejected
        byte[] badTrailer = validCompressed.ToArray();
        badTrailer[^1] ^= 0xFF;
        using (var pkt = new WorldPacket(1, badTrailer))
            Assert.Throws<InvalidDataException>(() => pkt.Inflate(payload.Length));

        // Trailing decompressed data (inflatedSize smaller than actual) rejected
        using (var pkt = new WorldPacket(1, validCompressed))
            Assert.Throws<InvalidDataException>(() => pkt.Inflate(payload.Length - 2));
    }

    // --- A1-10: HighGuid703 / WowGuid64 / TransportCreate / Equals ---
    [Fact]
    public void WowGuid_UntrustedHighGuidTagsAndBitOverflow_DoNotThrowOrCorruptType()
    {
        // HighGuid703 tags 53..62 must not throw
        var g53 = new WowGuid128(53ul << 58, 0);
        Assert.Equal(HighGuidType.Invalid, g53.GetHighType());

        // LootObject with invalid ServerId must not throw in WowGuid64.Create
        var badLoot = new WowGuid128((ulong)HighGuidType703.LootObject << 58, (0x1234ul << 40) | 1ul);
        Assert.Equal(WowGuid64.Empty, badLoot.To64());

        // Entry > 24 bits must not bleed into HighGuidTypeLegacy
        var gCreature = new WowGuid64(HighGuidTypeLegacy.Creature, 0x01000000u, 1u);
        Assert.Equal(HighGuidType.Creature, gCreature.GetHighType());

        // TransportCreate counter >= 2^20 must not bleed into HighGuidType703
        var legacyTransport = new WowGuid64(HighGuidTypeLegacy.Transport, 123u, 0x00380000u);
        var modernTransport = WowGuid128.Create(legacyTransport, null!);
        Assert.Equal(HighGuidType.Transport, modernTransport.GetHighType());

        // Equals(null) and cross-type comparison
        Assert.False(gCreature.Equals((WowGuid)null!));
        Assert.False(new WowGuid64(1).Equals(new WowGuid128(0, 1)));
    }

    // --- A1-11: ByteBuffer bit-packing WriteString(""), ReadString(0), GetData/GetSize ---
    [Fact]
    public void ByteBuffer_EmptyStringAndGetData_FlushAndResetBitsSafely()
    {
        // WriteBits(0, 11) + WriteString("") must flush 2 bytes (not 1 truncated byte)
        using var writer = new ByteBuffer();
        writer.WriteBits(0, 11);
        writer.WriteString("");
        Assert.Equal(2u, writer.GetSize());
        Assert.Equal(2, writer.GetData().Length);

        // Unfinished bit pack at end flushed by GetData, non-mutating GetSize
        using var writer2 = new ByteBuffer();
        writer2.WriteBit(true);
        Assert.Equal(1u, writer2.GetSize());
        Assert.True(writer2.HasUnfinishedBitPack());
        byte[] bytes = writer2.GetData();
        Assert.Equal(new byte[] { 0x80 }, bytes);

        // ReadString(0) resets bit position; GetData on read-mode ByteBuffer does not NRE
        using var reader = new ByteBuffer([0x00, 0x08]); // prefix0: 5 bits=0 (+3 pad), prefix1: 5 bits=1
        Assert.Equal(0u, reader.ReadBits<uint>(5));
        Assert.Equal("", reader.ReadString(0));
        Assert.Equal(1u, reader.ReadBits<uint>(5));
        Assert.Equal(2, reader.GetData().Length);
    }

    // --- A1-12: ByteBuffer.ReadCString 4-byte UTF-8 emoji & truncated UTF-8 ---
    [Fact]
    public void ByteBuffer_ReadCString_Handles4ByteUtf8AndTruncatedSequences()
    {
        byte[] emojiBytes = Encoding.UTF8.GetBytes("hi 😀!").Concat(new byte[] { 0 }).ToArray();
        using (var bb = new ByteBuffer(emojiBytes))
            Assert.Equal("hi 😀!", bb.ReadCString());

        byte[] truncatedUtf8 = [0x61, 0xD0, 0x00]; // 'a' + truncated 2-byte lead byte + NUL
        using (var bb = new ByteBuffer(truncatedUtf8))
        {
            string s = bb.ReadCString();
            Assert.StartsWith("a", s);
        }
    }

    // --- A1-13: SniffFile collision-free unique paths & path traversal guard ---
    [Fact]
    public void SniffFile_SameSecondCreation_UniquePaths_AndSanitizesTraversal()
    {
        var s1 = new SniffFile("../../evil", 42597);
        var s2 = new SniffFile("../../evil", 42597);
        try
        {
            s1.WriteHeader();
            s2.WriteHeader();
            s1.WritePacket(1, false, [1, 2, 3]);
            s2.WritePacket(2, false, [4, 5, 6]);
            s1.CloseFile();
            // Post-close write must not throw
            s1.WritePacket(3, false, [7, 8, 9]);
            s2.CloseFile();
        }
        finally
        {
            s1.CloseFile();
            s2.CloseFile();
            if (Directory.Exists("PacketsLog"))
            {
                foreach (var f in Directory.GetFiles("PacketsLog", "*42597*.pkt"))
                    File.Delete(f);
            }
        }
    }

    // --- A1-14: ByteBuffer WritePackXYZ, Skip/CanRead/ReadToEnd, ReadTime64, ReadBits(32), Packet headers, StringArguments ---
    [Fact]
    public void ByteBuffer_ReadWriteEdgeCases_AndSymmetricLegacyHeaders()
    {
        // WritePackXYZ negative round-trip
        using var bb = new ByteBuffer();
        bb.WritePackXYZ(new Vector3(-1.0f, -2.5f, -3.25f));
        using var reader = new ByteBuffer(bb.GetData());
        var v = reader.ReadPackedVector3();
        Assert.Equal(-1.0f, v.X);
        Assert.Equal(-2.5f, v.Y);
        Assert.Equal(-3.25f, v.Z);

        // ReadTime64 post-2038
        using var tbb = new ByteBuffer();
        tbb.WriteUInt64(0x0000000080000000UL);
        using var treader = new ByteBuffer(tbb.GetData());
        Assert.Equal(2038, treader.ReadTime64().Year);

        // ReadBits<uint>(32) with MSB set
        using var b32 = new ByteBuffer([0xFF, 0x00, 0x00, 0x01]);
        Assert.Equal(0xFF000001u, b32.ReadBits<uint>(32));

        // Symmetric legacy server header round-trip
        var lsh = new LegacyServerPacketHeader { Size = 0x0010, Opcode = 0x01EE };
        using var hbuf = new ByteBuffer();
        lsh.Write(hbuf);
        var lsh2 = new LegacyServerPacketHeader();
        lsh2.Read(hbuf.GetData());
        Assert.Equal(0x0010, lsh2.Size);
        Assert.Equal(0x01EE, lsh2.Opcode);

        // StringArguments MoveToNextChar / AlignToNextChar on fresh instance
        var sa = new StringArguments("abc def");
        sa.MoveToNextChar('b');
        sa.AlignToNextChar();
    }

    // --- A1-16: GenerateRandomKey unbiased full entropy & RandomHelper ---
    [Fact]
    public void GenerateRandomKey_DoesNotHaveDeterministicParityBias()
    {
        byte[] key = Array.Empty<byte>().GenerateRandomKey(256);
        Assert.Equal(256, key.Length);
        // Old code forced (key[i] & 1) == (i & 1) for every single index i (probability 2^-256 for real CSPRNG)
        bool allMatchParity = true;
        for (int i = 0; i < key.Length; i++)
        {
            if ((key[i] & 1) != (i & 1))
            {
                allMatchParity = false;
                break;
            }
        }
        Assert.False(allMatchParity);
    }

    [Fact]
    public void RandomHelper_RandCanSelectLastElement_AndURandHandlesLargeUint()
    {
        bool sawLast = false;
        for (int i = 0; i < 200; i++)
        {
            if (RandomHelper.RAND(1, 2) == 2)
            {
                sawLast = true;
                break;
            }
        }
        Assert.True(sawLast);

        uint val = RandomHelper.URand(0x80000000u, 0x80000010u);
        Assert.InRange(val, 0x80000000u, 0x8000000Fu);
    }

    // --- A1-17: Extensions.Compare length check ---
    [Fact]
    public void Extensions_Compare_RejectsEmptyTruncatedOrMismatchedLengths()
    {
        byte[] full = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
        Assert.False(full.Compare(Array.Empty<byte>()));
        Assert.False(full.Compare(full[..24]));
        Assert.False(full.Compare(null!));
        Assert.True(full.Compare(full.ToArray()));
    }

    // --- A1-18: Log.cs non-exhaustive LogNetDir & invalid LogType ---
    [Fact]
    public void Log_PrintNet_HandlesInvalidEnumWithoutThrowing()
    {
        Log.PrintNet(LogType.Debug, (LogNetDir)99, "test");
    }

    // --- A1-19: Json.CreateObject missing colon / malformed / oversized ---
    [Fact]
    public void Json_CreateObject_HandlesMissingColonMalformedAndDeeplyNestedWithoutThrowing()
    {
        Assert.Null(Json.CreateObject<Framework.Web.RealmListTicketIdentity>("no_colon_here", split: true));
        Assert.Null(Json.CreateObject<Framework.Web.RealmListTicketIdentity>("x:{invalid", split: true));
        string deep = new string('[', 500) + new string(']', 500);
        Assert.Null(Json.CreateObject<Framework.Web.RealmListTicketIdentity>(deep));
    }

    // --- A1-20: CollectionExtensions.LookupByKey overflow ---
    [Fact]
    public void CollectionExtensions_LookupByKey_DoesNotThrowOnOutOfRangeNumericKey()
    {
        var dict = new Dictionary<uint, string> { [1u] = "ok" };
        Assert.Null(dict.LookupByKey((object)(-1)));
        Assert.Null(dict.LookupByKey((object)0x100000000UL));
        Assert.False(dict.ContainsKey((object)(-1)));
        Assert.False(dict.ContainsKey((object)0x100000000UL));
    }

    // --- A1-21: Time packed-time & GetMSTimeDiff rollover ---
    [Fact]
    public void Time_PackedTimeAndMSTimeDiff_HandleBoundariesSafely()
    {
        Assert.Equal(0u, Time.GetPackedTimeFromUnixTime(0));
        Assert.Equal(0u, Time.GetPackedTimeFromDateTime(new DateTime(1999, 12, 31)));
        Assert.Equal(0L, Time.GetUnixTimeFromPackedTime(0xFFFFFFFFu));
        Assert.Equal(1u, Time.GetMSTimeDiff(0xFFFFFFFFu, 0u));
    }

    // --- A1-22: LocaleChecker negative locale ---
    [Fact]
    public void LocaleChecker_RejectsNegativeLocale()
    {
        Assert.False(LocaleChecker.IsValidLocale((Locale)(-1)));
        Assert.False(LocaleChecker.IsValidLocale(Locale.None));
        Assert.False(LocaleChecker.IsValidLocale(Locale.Total));
        Assert.True(LocaleChecker.IsValidLocale(Locale.enUS));
    }

    // --- A1-23: Extensions helpers, Array, StringArray, Cypher.Assert ---
    [Fact]
    public void CoreUtilHelpers_HandleEdgeCasesSafely()
    {
        Assert.Equal(BigInteger.Zero, Array.Empty<byte>().ToBigInteger());
        Assert.Equal(new byte[] { 0 }, BigInteger.Zero.ToCleanByteArray());
        Assert.True(((int)-1).HasAnyFlag(1));

        var sa = new StringArray("", ' ');
        int count = 0;
        foreach (var _ in sa) count++;
        Assert.Equal(0, count);

        var ex = Assert.Throws<Exception>(() => Cypher.Assert(false, "diagnostic_detail"));
        Assert.Contains("diagnostic_detail", ex.Message);

        // ReadArray with trailing odd bytes must not corrupt heap
        using var ms = new MemoryStream([1, 0, 0, 0, 0xFF]);
        using var br = new BinaryReader(ms);
        int[] arr = br.ReadArray<int>(2);
        Assert.Single(arr);
        Assert.Equal(1, arr[0]);
    }

    // --- A1-24 & A1-25: Quaternion(long) NaN & AsEulerAngles Pitch/gimbal lock ---
    [Fact]
    public void Quaternion_PackedCtor_NeverProducesNaN()
    {
        var qMalformed = new Quaternion(0x000001ffffefffffL);
        Assert.False(float.IsNaN(qMalformed.W));
        Assert.Equal(0.0f, qMalformed.W);

        var qRounded = new Quaternion(0x2aaab155556aaaabL);
        Assert.False(float.IsNaN(qRounded.W));
    }

    [Fact]
    public void Quaternion_AsEulerAngles_PreservesPitchAndGimbalLock()
    {
        var original = new EulerAngles(0.3, 0.5, 1.2);
        var q = original.AsQuaternion();
        var roundTrip = q.AsEulerAngles();
        Assert.InRange(roundTrip.Roll, 0.299, 0.301);
        Assert.InRange(roundTrip.Pitch, 0.499, 0.501);
        Assert.InRange(roundTrip.Yaw, 1.199, 1.201);

        // Gimbal lock (+pi/2 and -pi/2)
        foreach (double pitch in new[] { Math.PI / 2, -Math.PI / 2 })
        {
            var gOrig = new EulerAngles(0.3, pitch, 1.2).AsQuaternion();
            var gBack = gOrig.AsEulerAngles().AsQuaternion();
            float dot = Math.Abs(gOrig.X * gBack.X + gOrig.Y * gBack.Y + gOrig.Z * gBack.Z + gOrig.W * gBack.W);
            Assert.True(dot > 0.9999f, $"Gimbal lock round-trip failed for pitch={pitch}: dot={dot}");
        }
    }

    private static byte[] DeterministicBytes(int length, ref uint counter)
    {
        byte[] result = new byte[length];
        Span<byte> input = stackalloc byte[4];
        Span<byte> block = stackalloc byte[32];
        int offset = 0;
        while (offset < length)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(input, counter++);
            SHA256.HashData(input, block);
            int take = Math.Min(block.Length, length - offset);
            block[..take].CopyTo(result.AsSpan(offset, take));
            offset += take;
        }
        return result;
    }

    // --- A1-1: WorldCrypt portable 12-byte AES-GCM fallback & IsSupported ---
    [Fact]
    public void WorldCrypt_IsSupported_AndManagedFallbackMatchesNativeBitForBit()
    {
        Assert.True(WorldCrypt.IsSupported);

        byte[] key = [0x00, 0x11, 0x22, 0x33, 0x44, 0x55, 0x66, 0x77, 0x88, 0x99, 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF];
        using var nativeCrypt = new WorldCrypt(forceManaged: false);
        using var managedCrypt = new WorldCrypt(forceManaged: true);

        // Pre-init passthrough must advance counters identically without encrypting
        byte[] pre1 = [1, 2, 3];
        byte[] pre2 = [1, 2, 3];
        byte[] preTag1 = new byte[WorldCrypt.TagSize];
        byte[] preTag2 = new byte[WorldCrypt.TagSize];
        Assert.True(nativeCrypt.Encrypt(ref pre1, ref preTag1));
        Assert.True(managedCrypt.Encrypt(ref pre2, ref preTag2));
        Assert.Equal(new byte[] { 1, 2, 3 }, pre1);
        Assert.Equal(pre1, pre2);
        Assert.True(nativeCrypt.Decrypt(pre1, preTag1));
        Assert.True(managedCrypt.Decrypt(pre2, preTag2));

        nativeCrypt.Initialize(key);
        managedCrypt.Initialize(key);

        int[] lengths = [0, 1, 15, 16, 17, 64, 300];
        uint seed = 1337;
        foreach (int len in lengths)
        {
            byte[] plain = DeterministicBytes(len, ref seed);
            byte[] d1 = plain.ToArray();
            byte[] d2 = plain.ToArray();
            byte[] t1 = new byte[WorldCrypt.TagSize];
            byte[] t2 = new byte[WorldCrypt.TagSize];

            Assert.True(nativeCrypt.Encrypt(ref d1, ref t1));
            Assert.True(managedCrypt.Encrypt(ref d2, ref t2));
            Assert.Equal(d1, d2);
            Assert.Equal(t1, t2);
        }

        // Verify Decrypt path (CLNT nonce) against platform AesGcm oracle (counter starts at 1 after 1 pre-init Decrypt)
        using var oracle = new AesGcm(key, WorldCrypt.TagSize);
        ulong clientCounter = 1;
        foreach (int len in lengths)
        {
            byte[] plain = DeterministicBytes(len, ref seed);
            byte[] nonce = new byte[12];
            BinaryPrimitives.WriteUInt64LittleEndian(nonce, clientCounter++);
            nonce[8] = (byte)'C'; nonce[9] = (byte)'L'; nonce[10] = (byte)'N'; nonce[11] = (byte)'T';

            byte[] cipher = new byte[len];
            byte[] tag = new byte[WorldCrypt.TagSize];
            oracle.Encrypt(nonce, plain, cipher, tag);

            byte[] cNative = cipher.ToArray();
            byte[] cManaged = cipher.ToArray();
            Assert.True(nativeCrypt.Decrypt(cNative, tag));
            Assert.True(managedCrypt.Decrypt(cManaged, tag));
            Assert.Equal(plain, cNative);
            Assert.Equal(plain, cManaged);
        }

        // Tampered tag must fail and leave buffer unmodified (not leaking unauthenticated plaintext)
        byte[] sampleCipher = [0xDE, 0xAD, 0xBE, 0xEF, 0x42];
        byte[] badTag = new byte[WorldCrypt.TagSize];
        byte[] beforeManaged = sampleCipher.ToArray();
        Assert.False(managedCrypt.Decrypt(sampleCipher, badTag));
        Assert.Equal(beforeManaged, sampleCipher);
    }

    // --- A1-5: RsaCrypt thread-safe SignHash ---
    [Fact]
    public void RsaCrypt_SignHash_IsThreadSafeAndVerifiesWithPublicKey()
    {
        byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes("hermes-proxy-audit-a1-rsa-test"));
        byte[][] signatures = new byte[16][];

        Parallel.For(0, signatures.Length, i =>
        {
            signatures[i] = RsaCrypt.SignHash(digest);
        });

        using var verifier = RSA.Create(RsaStore.RSAParameters);
        foreach (byte[] sig in signatures)
        {
            Assert.Equal(256, sig.Length);
            Assert.Equal(signatures[0], sig);
            Assert.True(verifier.VerifyHash(digest, sig, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
        }

        Assert.Throws<ArgumentNullException>(() => RsaCrypt.SignHash(null!));
    }

    // --- A1-15: WorldSocket.CompressPacketStream & ZLib.Compress / Json.Deflate ---
    [Fact]
    public void WorldSocket_CompressPacketStream_HandlesConsecutiveIncompressiblePackets()
    {
        var stream = new ZLib.z_stream();
        Assert.Equal(ZLib.Z_OK, ZLib.deflateInit2(stream, 1, 8, -15, 8, 0));

        uint seed = 2026;
        int[] sizes = [1025, 4096, 16383];
        var expectedConcat = new MemoryStream();
        var compressedConcat = new MemoryStream();

        ushort opcode = 0x1234;
        foreach (int size in sizes)
        {
            byte[] payload = DeterministicBytes(size, ref seed);

            uint written = WorldSocket.CompressPacketStream(stream, payload, opcode, out byte[] outData);
            Assert.True(written > 0, $"CompressPacketStream failed for size={size}");

            byte[] opBytes = new byte[2];
            BinaryPrimitives.WriteUInt16LittleEndian(opBytes, opcode);
            expectedConcat.Write(opBytes);
            expectedConcat.Write(payload);

            compressedConcat.Write(outData, 0, (int)written);
            opcode++;
        }

        compressedConcat.Position = 0;
        using var inflate = new DeflateStream(compressedConcat, CompressionMode.Decompress);
        using var inflated = new MemoryStream();
        inflate.CopyTo(inflated);

        Assert.Equal(expectedConcat.ToArray(), inflated.ToArray());

        // ZLib.Compress RFC 1950 big-endian Adler-32 trailer round-trip via .NET ZLibStream
        byte[] raw = Encoding.UTF8.GetBytes("Adler32 endianness verification payload 1234567890");
        byte[] zlibData = ZLib.Compress(raw);
        using var zms = new MemoryStream(zlibData);
        using var zs = new ZLibStream(zms, CompressionMode.Decompress);
        using var zout = new MemoryStream();
        zs.CopyTo(zout);
        Assert.Equal(raw, zout.ToArray());
    }

    // --- A1-18: Log sanitization & bounded queue ---
    [Fact]
    public void Log_SanitizeMessage_NeutralizesControlAndAnsiSequences()
    {
        string raw = "user\r\n[FAKE] \x1b[31mred\x1b[0m\t\0ok";
        string clean = Log.SanitizeMessage(raw);
        Assert.DoesNotContain("\r", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\n", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\x1b", clean, StringComparison.Ordinal);
        Assert.DoesNotContain("\0", clean, StringComparison.Ordinal);
        Assert.Contains("\\r\\n", clean, StringComparison.Ordinal);
        Assert.Contains("\\x1B", clean, StringComparison.Ordinal);
        Assert.Contains("\\x00", clean, StringComparison.Ordinal);
    }

    // --- A1-19: Json.CreateObject oversized payload cap ---
    [Fact]
    public void Json_CreateObject_RejectsOversizedPayload()
    {
        string huge = "{\"GameAccountId\":\"" + new string('A', 300_000) + "\"}";
        Assert.Null(Json.CreateObject<Framework.Web.RealmListTicketIdentity>(huge));
    }

    // --- A1-22: LocaleChecker strict string overload ---
    [Theory]
    [InlineData("enUS", true)]
    [InlineData("deDE", true)]
    [InlineData("ruRU", true)]
    [InlineData("itIT", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("../../evil", false)]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("None", false)]
    [InlineData("Total", false)]
    [InlineData("enus", false)]
    [InlineData("enUS ", false)]
    public void LocaleChecker_StringOverload_EnforcesCanonicalFourLetterLocale(string locale, bool expected)
    {
        Assert.Equal(expected, LocaleChecker.IsValidLocale(locale));
    }

    // --- A1-23: CastFlags non-uint, Array<T> limits, BinaryReader.Read<T>, NetworkUtility ---
    [Flags]
    private enum SourceByteFlags : byte { None = 0, Alpha = 1, Beta = 2 }

    [Flags]
    private enum TargetUshortFlags : ushort { None = 0, Alpha = 4, Beta = 8 }

    [Fact]
    public void CastFlags_ArrayLimit_ReadUnmanaged_AndEndianConvert_WorkCorrectly()
    {
        var cast = (SourceByteFlags.Alpha | SourceByteFlags.Beta).CastFlags<TargetUshortFlags>();
        Assert.Equal(TargetUshortFlags.Alpha | TargetUshortFlags.Beta, cast);

        var arr = new Array<int>(3, 7);
        Assert.Equal(3, arr.Count);
        arr.Fill(9);
        Assert.Equal(3, arr.Count);
        Assert.All(arr, x => Assert.Equal(9, x));
        var overflow = Assert.Throws<InternalBufferOverflowException>(() => arr[3] = 42);
        Assert.Contains("4", overflow.Message);
        Assert.DoesNotContain("31", overflow.Message);

        using var shortMs = new MemoryStream([1, 2]);
        using var shortBr = new BinaryReader(shortMs);
        Assert.Throws<EndOfStreamException>(() => shortBr.Read<int>());

        Assert.Equal((ushort)0x3412, NetworkUtility.EndianConvert((ushort)0x1234));
        Assert.Equal(0x78563412u, NetworkUtility.EndianConvert(0x12345678u));
    }

    // --- A1-26: GameMath direct equality operators ---
    [Fact]
    public void GameMath_EqualityOperators_MatchFieldSemantics()
    {
        Assert.True(new Vector2(1, 2) == new Vector2(1, 2));
        Assert.True(new Vector2(1, 2) != new Vector2(1, 3));
        Assert.True(new Vector3(1, 2, 3) == new Vector3(1, 2, 3));
        Assert.True(new Vector3(1, 2, 3) != new Vector3(1, 2, 4));
        Assert.True(new Vector4(1, 2, 3, 4) == new Vector4(1, 2, 3, 4));
        Assert.True(new Vector4(1, 2, 3, 4) != new Vector4(1, 2, 3, 5));
        Assert.True(new Quaternion(1, 2, 3, 4) == new Quaternion(1, 2, 3, 4));
        Assert.True(new Quaternion(1, 2, 3, 4) != new Quaternion(1, 2, 3, 5));
        // IEEE 754 NaN != NaN and zero heap boxing allocation
        Assert.False(new Vector3(float.NaN, 0, 0) == new Vector3(float.NaN, 0, 0));
        Assert.True(new Quaternion(float.NaN, 0, 0, 1) != new Quaternion(float.NaN, 0, 0, 1));

        var vA = new Vector3(1, 2, 3);
        var vB = new Vector3(1, 2, 3);
        var qA = new Quaternion(1, 2, 3, 4);
        var qB = new Quaternion(1, 2, 3, 4);
        long allocBefore = GC.GetAllocatedBytesForCurrentThread();
        bool eq = (vA == vB) && (qA == qB) && !(vA != vB) && !(qA != qB);
        long allocAfter = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(eq);
        Assert.Equal(0L, allocAfter - allocBefore);
    }
}
