using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Framework;
using Framework.Constants;
using Framework.IO;
using HermesProxy.Enums;
using HermesProxy.World;
using HermesProxy.World.Enums;
using HermesProxy.World.Objects;
using HermesProxy.World.Server;
using HermesProxy.World.Server.Packets;
using Xunit;

namespace HermesProxy.Tests;

public class AuditB2GameplayTests
{
    public AuditB2GameplayTests()
    {
        if (Settings.ClientBuild == ClientVersionBuild.Zero)
            Settings.ClientBuild = ClientVersionBuild.V1_14_2_42597;
        if (Settings.ServerBuild == ClientVersionBuild.Zero)
            Settings.ServerBuild = ClientVersionBuild.V1_12_1_5875;
    }

    // --- B2-1: HotfixRecord concurrent read & BroadcastText empty/null safety ---
    [Fact]
    public async Task HotfixRecord_GetContentBytes_IsThreadSafeUnderConcurrentReads()
    {
        var record = new HotfixRecord
        {
            HotfixId = 1,
            UniqueId = 1,
            TableHash = DB2Hash.Item,
            RecordId = 123,
            Status = HotfixStatus.Valid
        };
        for (int i = 0; i < 64; i++)
            record.HotfixContent.WriteInt32(i * 17);

        byte[] expected = record.GetContentBytes();
        Assert.Equal(256, expected.Length);

        var tasks = new Task[16];
        for (int t = 0; t < tasks.Length; t++)
        {
            tasks[t] = Task.Run(() =>
            {
                for (int iter = 0; iter < 100; iter++)
                {
                    byte[] got = record.GetContentBytes();
                    Assert.Equal(expected, got);
                }
            });
        }
        await Task.WhenAll(tasks);
    }

    [Fact]
    public void GameData_GetBroadcastTextId_HandlesEmptyStoreAndNullEmoteArrays()
    {
        string uniqueMale = "audit_b2_broadcast_" + Guid.NewGuid().ToString("N");
        uint id1 = GameData.GetBroadcastTextId(uniqueMale, "", 0, null, null);
        Assert.True(id1 > 0);
        uint id2 = GameData.GetBroadcastTextId(uniqueMale, "", 0, Array.Empty<ushort>(), Array.Empty<ushort>());
        Assert.Equal(id1, id2);
        Assert.NotNull(GameData.GetBroadcastText(id1));
    }

    // --- B2-2: SpellCastRequest & CreateCharacter bounds + struct read ---
    [Fact]
    public void SpellCastRequest_Read_PopulatesStructsAndRejectsOverflowCounts()
    {
        var validBuf = new WorldPacket(Opcode.CMSG_CAST_SPELL);
        validBuf.WritePackedGuid128(WowGuid128.Empty); // CastID
        validBuf.WriteUInt32(0); // Misc[0]
        validBuf.WriteUInt32(0); // Misc[1]
        validBuf.WriteUInt32(133); // SpellID
        validBuf.WriteUInt32(0); // SpellXSpellVisualID
        validBuf.WriteFloat(0f); // Pitch
        validBuf.WriteFloat(0f); // Speed
        validBuf.WritePackedGuid128(WowGuid128.Empty); // CraftingNPC
        validBuf.WriteUInt32(1); // optionalReagents
        validBuf.WriteUInt32(1); // optionalCurrencies
        // reagent
        validBuf.WriteInt32(555);
        validBuf.WriteInt32(1);
        validBuf.WriteInt32(2);
        // currency
        validBuf.WriteInt32(777);
        validBuf.WriteInt32(0);
        validBuf.WriteInt32(10);
        // SendCastFlags(5) + hasMoveUpdate(1) + weightCount(2)
        validBuf.WriteBits(0u, 5);
        validBuf.WriteBit(false);
        validBuf.WriteBits(0u, 2);
        // SpellTargetData minimal: Flags(28 bits), hasSrc(1), hasDst(1), hasOrient(1), hasMap(1), nameLen(7)
        validBuf.WriteBits(0u, 28);
        validBuf.WriteBit(false);
        validBuf.WriteBit(false);
        validBuf.WriteBit(false);
        validBuf.WriteBit(false);
        validBuf.WriteBits(0u, 7);
        validBuf.FlushBits();
        validBuf.WritePackedGuid128(WowGuid128.Empty); // Unit
        validBuf.WritePackedGuid128(WowGuid128.Empty); // Item

        var readPkt = new WorldPacket((uint)Opcode.CMSG_CAST_SPELL, validBuf.GetData());
        var req = new SpellCastRequest();
        req.Read(readPkt);

        Assert.Single(req.OptionalReagents);
        Assert.Equal(555, req.OptionalReagents[0].ItemID);
        Assert.Equal(2, req.OptionalReagents[0].Count);
        Assert.Single(req.OptionalCurrencies);
        Assert.Equal(777, req.OptionalCurrencies[0].CurrencyID);
        Assert.Equal(10, req.OptionalCurrencies[0].Count);

        // Overflow reagent count must throw InvalidDataException, not OOB
        var badBuf = new WorldPacket(Opcode.CMSG_CAST_SPELL);
        badBuf.WritePackedGuid128(WowGuid128.Empty);
        badBuf.WriteUInt32(0);
        badBuf.WriteUInt32(0);
        badBuf.WriteUInt32(133);
        badBuf.WriteUInt32(0);
        badBuf.WriteFloat(0f);
        badBuf.WriteFloat(0f);
        badBuf.WritePackedGuid128(WowGuid128.Empty);
        badBuf.WriteUInt32(99); // exceeds limit 3
        badBuf.WriteUInt32(0);

        var badRead = new WorldPacket((uint)Opcode.CMSG_CAST_SPELL, badBuf.GetData());
        Assert.Throws<InvalidDataException>(() => new SpellCastRequest().Read(badRead));
    }

    [Fact]
    public void CreateCharacter_Read_RejectsExcessiveCustomizationCount()
    {
        var pkt = new WorldPacket(Opcode.CMSG_CREATE_CHARACTER);
        pkt.WriteBits(4u, 6); // nameLen
        pkt.WriteBit(false); // hasTemplateSet
        pkt.WriteBit(false); // IsTrialBoost
        pkt.WriteBit(false); // UseNPE
        pkt.FlushBits();
        pkt.WriteUInt8((byte)Race.Human);
        pkt.WriteUInt8((byte)Class.Warrior);
        pkt.WriteUInt8((byte)Gender.Male);
        pkt.WriteUInt32(100); // > 50 limit
        pkt.WriteString("Test");

        var readPkt = new WorldPacket((uint)Opcode.CMSG_CREATE_CHARACTER, pkt.GetData());
        var cc = new CreateCharacter(readPkt);
        Assert.Throws<InvalidDataException>(() => cc.Read());
    }

    // --- B2-3: MountSpecial OOM guard ---
    [Fact]
    public void MountSpecial_Read_RejectsHugeCountWithoutAllocating()
    {
        var pkt = new WorldPacket(Opcode.CMSG_MOUNT_SPECIAL_ANIM);
        pkt.WriteUInt32(0x7FFFFFFFu);
        pkt.WriteInt32(0);

        var readPkt = new WorldPacket((uint)Opcode.CMSG_MOUNT_SPECIAL_ANIM, pkt.GetData());
        var mount = new MountSpecial(readPkt);
        Assert.Throws<InvalidDataException>(() => mount.Read());
    }

    // --- B2-4 & B2-13: TaxiHandler bounds & directed pathing ---
    [Fact]
    public void TaxiHandler_BoundsChecksNodesAndEnforcesDirectedPaths()
    {
        Assert.False(WorldSocket.IsTaxiNodeKnown(0, new List<byte> { 0xFF }));
        Assert.False(WorldSocket.IsTaxiNodeKnown(1, null));
        Assert.False(WorldSocket.IsTaxiNodeKnown(1, new List<byte>()));
        Assert.False(WorldSocket.IsTaxiNodeKnown(9999, new List<byte> { 0xFF }));
        Assert.True(WorldSocket.IsTaxiNodeKnown(1, new List<byte> { 0x01 }));

        // Out-of-bounds node IDs must not crash Dijkstra
        var path = WorldSocket.GetTaxiPath(1, 999999, new List<byte> { 0xFF });
        Assert.Single(path);

        // Directed path check
        uint testPathId = 999991u;
        GameData.TaxiPaths[testPathId] = new TaxiPath { Id = testPathId, From = 201, To = 202, Cost = 100 };
        try
        {
            Assert.True(WorldSocket.TaxiPathExist(201, 202));
            Assert.False(WorldSocket.TaxiPathExist(202, 201));
        }
        finally
        {
            GameData.TaxiPaths.Remove(testPathId);
        }
    }

    // --- B2-6: ReorderCharacters duplicate GUIDs ---
    [Fact]
    public void ReorderCharacters_Read_OverwritesDuplicateGuidsSafely()
    {
        var guid = WowGuid128.Create(HighGuidType703.Player, 77);
        var pkt = new WorldPacket((uint)Opcode.CMSG_REORDER_CHARACTERS);
        pkt.WriteBits(2u, 9);
        pkt.FlushBits();
        pkt.WritePackedGuid128(guid);
        pkt.WriteUInt8(0);
        pkt.WritePackedGuid128(guid);
        pkt.WriteUInt8(3);

        var readPkt = new WorldPacket((uint)Opcode.CMSG_REORDER_CHARACTERS, pkt.GetData());
        var reorder = new ReorderCharacters(readPkt);
        reorder.Read();
        Assert.Single(reorder.changedPositionsList);
        Assert.Equal((byte)3, reorder.changedPositionsList[guid.Low]);
    }

    // --- B2-7: MovementInfo.ClampOrientation O(1) & non-finite safety ---
    [Fact]
    public void MovementInfo_ClampOrientation_HandlesNonFiniteAndHugeAnglesInConstantTime()
    {
        float nan = float.NaN;
        MovementInfo.ClampOrientation(ref nan);
        Assert.Equal(0f, nan);

        float posInf = float.PositiveInfinity;
        MovementInfo.ClampOrientation(ref posInf);
        Assert.Equal(0f, posInf);

        float negInf = float.NegativeInfinity;
        MovementInfo.ClampOrientation(ref negInf);
        Assert.Equal(0f, negInf);

        float huge = 1e20f;
        MovementInfo.ClampOrientation(ref huge);
        Assert.InRange(huge, 0f, (float)(Math.PI * 2.0));

        float neg = -1.0f;
        MovementInfo.ClampOrientation(ref neg);
        Assert.InRange(neg, 0f, (float)(Math.PI * 2.0));
    }

    // --- B2-15: PetSpells Flag << 8 and GenerateRandomCharacterNameResult bit/UTF-8 ---
    [Fact]
    public void PetSpells_Write_EncodesFlagInHighByteOfCommandWord()
    {
        var pkt = new PetSpells
        {
            PetGUID = WowGuid128.Empty,
            CreatureFamily = 1,
            Specialization = 0,
            TimeLimit = 0,
            CommandState = (CommandStates)0x02,
            Flag = 0x05,
            ReactState = (ReactStates)0x01
        };
        pkt.WritePacketData();

        var reader = new WorldPacket((uint)Opcode.SMSG_PET_SPELLS_MESSAGE, pkt.GetData());
        reader.ReadPackedGuid128();
        reader.ReadUInt16(); // CreatureFamily
        reader.ReadInt16();  // Specialization
        reader.ReadUInt32(); // TimeLimit
        ushort commandAndFlag = reader.ReadUInt16();
        Assert.Equal((ushort)(0x02 | (0x05 << 8)), commandAndFlag);
    }

    [Fact]
    public void GenerateRandomCharacterNameResult_Write_UsesSingleBitAndUtf8ByteCount()
    {
        string name = "Árthas";
        int expectedUtf8Len = Encoding.UTF8.GetByteCount(name);
        Assert.NotEqual(name.Length, expectedUtf8Len);

        var pkt = new GenerateRandomCharacterNameResult { Success = true, Name = name };
        pkt.WritePacketData();

        var reader = new WorldPacket((uint)Opcode.SMSG_GENERATE_RANDOM_CHARACTER_NAME_RESULT, pkt.GetData());
        bool success = reader.HasBit();
        uint len = reader.ReadBits<uint>(6);
        string decoded = reader.ReadString(len);

        Assert.True(success);
        Assert.Equal((uint)expectedUtf8Len, len);
        Assert.Equal(name, decoded);
    }

    // --- B2-16: GetUnitCompleteDisplayScale uses ModelId ---
    [Fact]
    public void GameData_GetUnitCompleteDisplayScale_UsesDisplayModelId()
    {
        const uint testDisplayId = 999001u;
        const uint testModelId = 999002u;
        GameData.CreatureDisplayInfos[testDisplayId] = new CreatureDisplayInfo(testModelId, 2.0f);
        GameData.CreatureModelCollisionHeights[testModelId] = new CreatureModelCollisionHeight(3.0f, 1.0f, 1.0f);
        try
        {
            float scale = GameData.GetUnitCompleteDisplayScale(testDisplayId);
            Assert.Equal(6.0f, scale, precision: 3);
        }
        finally
        {
            GameData.CreatureDisplayInfos.Remove(testDisplayId);
            GameData.CreatureModelCollisionHeights.Remove(testModelId);
        }
    }

    // --- B2-17: Safe enum conversions on unknown wire values ---
    [Fact]
    public void VersionChecker_EnumConverters_DoNotThrowOnUnknownValues()
    {
        _ = LegacyVersion.ConvertSpellCastResult(999999u);
        _ = LegacyVersion.ConvertQuestGiverStatus(250);
        _ = LegacyVersion.ConvertInventoryResult(999999u);
        _ = ModernVersion.ConvertResponseCodesValue(254);
        _ = ModernVersion.ConvertSocketColor(254);
    }

    // --- B2-19: QueryPlayerNames count cap ---
    [Fact]
    public void QueryPlayerNames_Read_RejectsExcessiveCount()
    {
        var pkt = new WorldPacket((uint)Opcode.CMSG_QUERY_PLAYER_NAMES);
        pkt.WriteUInt32(10000u);

        var readPkt = new WorldPacket((uint)Opcode.CMSG_QUERY_PLAYER_NAMES, pkt.GetData());
        var q = new QueryPlayerNames(readPkt);
        Assert.Throws<InvalidDataException>(() => q.Read());
    }
}
