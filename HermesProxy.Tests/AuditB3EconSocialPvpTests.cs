using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using Framework;
using Framework.Constants;
using HermesProxy.Enums;
using HermesProxy.World;
using HermesProxy.World.Client;
using HermesProxy.World.Enums;
using HermesProxy.World.Objects;
using HermesProxy.World.Server;
using HermesProxy.World.Server.Packets;
using Xunit;

namespace HermesProxy.Tests;

public class AuditB3EconSocialPvpTests
{
    public AuditB3EconSocialPvpTests()
    {
        if (Settings.ClientBuild == ClientVersionBuild.Zero)
            Settings.ClientBuild = ClientVersionBuild.V1_14_2_42597;
        if (Settings.ServerBuild == ClientVersionBuild.Zero)
            Settings.ServerBuild = ClientVersionBuild.V1_12_1_5875;
    }

    // --- B3-1: AuctionListBidderItems.Read appends cleanly & rejects truncated counts ---
    [Fact]
    public void AuctionListBidderItems_Read_AppendsIdsAndRejectsTruncatedCount()
    {
        var validBuf = new WorldPacket((uint)Opcode.CMSG_AUCTION_LIST_BIDDED_ITEMS);
        validBuf.WritePackedGuid128(WowGuid128.Empty);
        validBuf.WriteUInt32(0); // Offset
        validBuf.WriteBits(2u, 7);
        validBuf.FlushBits();
        validBuf.WriteUInt32(1001u);
        validBuf.WriteUInt32(2002u);

        var readPkt = new WorldPacket((uint)Opcode.CMSG_AUCTION_LIST_BIDDED_ITEMS, validBuf.GetData());
        var bidder = new AuctionListBidderItems(readPkt);
        bidder.Read();

        Assert.Equal(2, bidder.AuctionItemIDs.Count);
        Assert.Equal(1001u, bidder.AuctionItemIDs[0]);
        Assert.Equal(2002u, bidder.AuctionItemIDs[1]);

        var badBuf = new WorldPacket((uint)Opcode.CMSG_AUCTION_LIST_BIDDED_ITEMS);
        badBuf.WritePackedGuid128(WowGuid128.Empty);
        badBuf.WriteUInt32(0);
        badBuf.WriteBits(10u, 7);
        badBuf.FlushBits();
        badBuf.WriteUInt32(1001u); // only 1 of 10 present

        var badRead = new WorldPacket((uint)Opcode.CMSG_AUCTION_LIST_BIDDED_ITEMS, badBuf.GetData());
        Assert.Throws<InvalidDataException>(() => new AuctionListBidderItems(badRead).Read());
    }

    // --- B3-2: CTextEmote.Read OOM guard ---
    [Fact]
    public void CTextEmote_Read_RejectsHugeCountWithoutAllocating()
    {
        var pkt = new WorldPacket((uint)Opcode.CMSG_SEND_TEXT_EMOTE);
        pkt.WritePackedGuid128(WowGuid128.Empty);
        pkt.WriteInt32(10);
        pkt.WriteInt32(0);
        pkt.WriteUInt32(0x7FFFFFFFu); // huge visual kit count
        pkt.WriteInt32(0);

        var readPkt = new WorldPacket((uint)Opcode.CMSG_SEND_TEXT_EMOTE, pkt.GetData());
        var emote = new CTextEmote(readPkt);
        Assert.Throws<InvalidDataException>(() => emote.Read());
    }

    // --- B3-3: ItemModList.Read limit enforcement ---
    [Fact]
    public void ItemModList_Read_PopulatesWithinLimitAndRejectsOverflow()
    {
        var validBuf = new WorldPacket((uint)Opcode.CMSG_BUY_ITEM);
        validBuf.WriteBits(2u, 6);
        validBuf.FlushBits();
        validBuf.WriteUInt32(42u);
        validBuf.WriteUInt8(1);
        validBuf.WriteUInt32(99u);
        validBuf.WriteUInt8(2);

        var readPkt = new WorldPacket((uint)Opcode.CMSG_BUY_ITEM, validBuf.GetData());
        var mods = new ItemModList();
        mods.Read(readPkt);
        Assert.Equal(2, mods.Values.Count);
        Assert.Equal(42u, mods.Values[0].Value);
        Assert.Equal(99u, mods.Values[1].Value);

        var badBuf = new WorldPacket((uint)Opcode.CMSG_BUY_ITEM);
        badBuf.WriteBits(63u, 6); // exceeds ItemModifier.Max (38)
        badBuf.FlushBits();
        var badRead = new WorldPacket((uint)Opcode.CMSG_BUY_ITEM, badBuf.GetData());
        Assert.Throws<InvalidDataException>(() => new ItemModList().Read(badRead));
    }

    // --- B3-4: ChatMessageTypeHelper safe conversions ---
    [Fact]
    public void ChatMessageTypeHelper_ConvertsEdgeCasesWithoutThrowing()
    {
        Assert.True(ChatMessageTypeHelper.TryConvertModernToVanilla(ChatMessageTypeModern.InstanceChat, true, out var vBg));
        Assert.Equal(ChatMessageTypeVanilla.Battleground, vBg);

        Assert.True(ChatMessageTypeHelper.TryConvertModernToVanilla(ChatMessageTypeModern.InstanceChat, false, out var vParty));
        Assert.Equal(ChatMessageTypeVanilla.Party, vParty);

        Assert.True(ChatMessageTypeHelper.TryConvertModernToVanilla(ChatMessageTypeModern.PartyLeader, false, out var vPl));
        Assert.Equal(ChatMessageTypeVanilla.Party, vPl);

        Assert.True(ChatMessageTypeHelper.TryConvertModernToWotLK(ChatMessageTypeModern.InstanceChatLeader, false, out var wPl));
        Assert.Equal(ChatMessageTypeWotLK.PartyLeader, wPl);

        Assert.True(ChatMessageTypeHelper.TryConvertWotLKToModern(ChatMessageTypeWotLK.WhisperForeign, out var mForeign));
        Assert.Equal(ChatMessageTypeModern.Whisper2, mForeign);

        Assert.True(ChatMessageTypeHelper.TryConvertWotLKToModern(ChatMessageTypeWotLK.BattleNet, out var mBn));
        Assert.Equal(ChatMessageTypeModern.BnWhisper, mBn);

        // Unknown wire values must return false instead of throwing ArgumentException
        Assert.False(ChatMessageTypeHelper.TryConvertModernToVanilla((ChatMessageTypeModern)200, false, out _));
        Assert.False(ChatMessageTypeHelper.TryConvertModernToWotLK((ChatMessageTypeModern)200, false, out _));
        Assert.False(ChatMessageTypeHelper.TryConvertVanillaToModern((ChatMessageTypeVanilla)200, out _));
        Assert.False(ChatMessageTypeHelper.TryConvertWotLKToModern((ChatMessageTypeWotLK)200, out _));

        // Unknown ChatTag wire byte must safely map to ChatFlags.None
        Assert.Equal(ChatFlags.GM, ChatMessageTypeHelper.ConvertChatTagToFlags(ChatTag.GM));
        Assert.Equal(ChatFlags.None, ChatMessageTypeHelper.ConvertChatTagToFlags((ChatTag)99));
    }

    // --- B3-8: Mail split validation (money range, max attachments, Vanilla multi-item COD, money preservation) ---
    [Fact]
    public void MailHandler_PlanMailSplits_ValidatesBoundsRejectsMultiCodAndPreservesFullMoney()
    {
        var twoItems = new List<SendMail.MailAttachment>
        {
            new SendMail.MailAttachment { AttachPosition = 0, ItemGUID = WowGuid128.Create(HighGuidType703.Item, 1) },
            new SendMail.MailAttachment { AttachPosition = 1, ItemGUID = WowGuid128.Create(HighGuidType703.Item, 2) }
        };

        // Negative or > uint.MaxValue money/COD rejected
        Assert.Null(WorldSocket.PlanMailSplits(-1, 0, twoItems, true, out string errNeg));
        Assert.NotNull(errNeg);
        Assert.Null(WorldSocket.PlanMailSplits((long)uint.MaxValue + 1, 0, twoItems, true, out string errBig));
        Assert.NotNull(errBig);
        Assert.Null(WorldSocket.PlanMailSplits(0, (long)uint.MaxValue + 1, twoItems, true, out string errBigCod));
        Assert.NotNull(errBigCod);

        // > 12 attachments rejected
        var tooMany = new List<SendMail.MailAttachment>();
        for (byte i = 0; i < 13; i++)
            tooMany.Add(new SendMail.MailAttachment { AttachPosition = i, ItemGUID = WowGuid128.Create(HighGuidType703.Item, (ulong)(i + 1)) });
        Assert.Null(WorldSocket.PlanMailSplits(0, 0, tooMany, true, out string errTooMany));
        Assert.NotNull(errTooMany);

        // Vanilla multi-attachment COD rejected instead of truncating 1c COD to 0c
        Assert.Null(WorldSocket.PlanMailSplits(0, 1, twoItems, supportsMultiAttachments: false, out string errCod));
        Assert.NotNull(errCod);

        // Vanilla multi-attachment SendMoney puts full copper on first mail and 0 on subsequent mails (no copper lost)
        var splits = WorldSocket.PlanMailSplits(101, 0, twoItems, supportsMultiAttachments: false, out string errOk);
        Assert.Null(errOk);
        Assert.NotNull(splits);
        Assert.Equal(2, splits.Count);
        Assert.Equal(101u, splits[0].SendMoney);
        Assert.Equal(0u, splits[1].SendMoney);
        Assert.Single(splits[0].Attachments);
        Assert.Single(splits[1].Attachments);

        // TBC keeps single mail with both attachments and COD intact
        var tbcSplits = WorldSocket.PlanMailSplits(0, 500, twoItems, supportsMultiAttachments: true, out string errTbc);
        Assert.Null(errTbc);
        Assert.NotNull(tbcSplits);
        Assert.Single(tbcSplits);
        Assert.Equal(500u, tbcSplits[0].Cod);
        Assert.Equal(2, tbcSplits[0].Attachments.Count);
    }

    // --- B3-11: BattleFieldQueue per-slot arena team size & active slot ---
    [Fact]
    public void GameSessionData_BattleFieldQueueTracking_StoresPerSlotArenaSizeAndActiveSlot()
    {
        var global = new GlobalSessionData { Username = "bgtest" };
        var state = global.GameState;

        state.StoreBattleFieldQueueType(2, 6);
        state.StoreBattleFieldQueueArenaSize(2, 3); // 3v3 in slot 2
        state.StoreBattleFieldQueueType(3, 6);
        state.StoreBattleFieldQueueArenaSize(3, 5); // 5v5 in slot 3
        state.ActiveBattleFieldQueueSlot = 3;

        Assert.Equal((byte)3, state.GetBattleFieldQueueArenaSize(2));
        Assert.Equal((byte)5, state.GetBattleFieldQueueArenaSize(3));
        Assert.Equal((byte)0, state.GetBattleFieldQueueArenaSize(1));
        Assert.Equal(3u, state.ActiveBattleFieldQueueSlot);
    }

    // --- B3-13: Guild event bank money 64-bit hex & GuildEventPlayerLeft empty RemoverGUID ---
    [Fact]
    public void GuildEventPackets_SerializeEmptyRemoverAndTabIdsSafely()
    {
        // High-bit 32-bit hex (> 214,748g) must parse as positive ulong without sign extension
        Assert.True(ulong.TryParse("80000000", NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong bankMoney));
        Assert.Equal(0x80000000UL, bankMoney);

        var left = new GuildEventPlayerLeft
        {
            Removed = true,
            LeaverGUID = WowGuid128.Create(HighGuidType703.Player, 1),
            LeaverName = "KickedPlayer",
            RemoverGUID = WowGuid128.Empty,
            RemoverName = "OfficerName"
        };
        left.WritePacketData();
        Assert.NotEmpty(left.GetData());

        var tabMod = new GuildEventTabModified { Tab = 2, Name = "Consumables", Icon = "INV_Potion_01" };
        tabMod.WritePacketData();
        var reader = new WorldPacket((uint)Opcode.SMSG_GUILD_EVENT_TAB_MODIFIED, tabMod.GetData());
        Assert.Equal(2, reader.ReadInt32());
    }

    // --- B3-14: QuestHandler.ReadExtraQuestInfo sets ItemCount and clamps oversized arrays without stream drift ---
    [Fact]
    public void QuestHandler_ReadExtraQuestInfo_SetsItemCountAndClampsOversizedCountsWithoutDrift()
    {
        var pkt = new WorldPacket((uint)Opcode.SMSG_QUEST_GIVER_QUEST_DETAILS);
        // 8 choice items (array capacity is 6)
        pkt.WriteUInt32(8u);
        for (uint i = 0; i < 8; i++)
        {
            pkt.WriteUInt32(1000u + i); // itemId
            pkt.WriteUInt32(1u + i);    // qty
            pkt.WriteUInt32(5000u + i); // displayId
        }
        // 6 reward items (array capacity is 4)
        pkt.WriteUInt32(6u);
        for (uint i = 0; i < 6; i++)
        {
            pkt.WriteUInt32(2000u + i); // itemId
            pkt.WriteUInt32(10u + i);   // qty
            pkt.WriteUInt32(6000u + i); // displayId
        }
        // Money + SpellCompletionID (Vanilla 1.12.1 layout)
        pkt.WriteUInt32(12345u); // Money
        pkt.WriteUInt32(777u);   // SpellCompletionID

        var readPkt = new WorldPacket((uint)Opcode.SMSG_QUEST_GIVER_QUEST_DETAILS, pkt.GetData());
        var rewards = new QuestRewards();
        WorldClient.ReadExtraQuestInfo(readPkt, rewards, readFlags: false);

        Assert.Equal(6u, rewards.ChoiceItemCount);
        Assert.Equal(1005u, rewards.ChoiceItems[5].Item.ItemID);
        Assert.Equal(4u, rewards.ItemCount);
        Assert.Equal(2003u, rewards.ItemID[3]);
        Assert.Equal(13u, rewards.ItemQty[3]);
        Assert.Equal(12345u, rewards.Money);
        Assert.Equal(777u, rewards.SpellCompletionID);
    }

    // --- B3-16: CheckAddonPrefix preserves tabs in payload & handles concurrent access ---
    [Fact]
    public async Task ChatPkt_CheckAddonPrefix_PreservesTabsInPayloadAndIsThreadSafe()
    {
        var prefixes = new ConcurrentDictionary<string, byte>();
        prefixes["DBM"] = 0;

        uint lang = (uint)Language.Addon;
        string text = "DBM\tPULL\t10\tBOSS";
        string prefix = "";

        Assert.True(ChatPkt.CheckAddonPrefix(prefixes, ref lang, ref text, ref prefix));
        Assert.Equal((uint)Language.AddonBfA, lang);
        Assert.Equal("DBM", prefix);
        Assert.Equal("PULL\t10\tBOSS", text);

        // Unregistered prefix rejected
        uint lang2 = (uint)Language.Addon;
        string text2 = "UNKNOWN\tdata";
        string prefix2 = "";
        Assert.False(ChatPkt.CheckAddonPrefix(prefixes, ref lang2, ref text2, ref prefix2));

        // Concurrent register & lookup
        var writer = Task.Run(() =>
        {
            for (int i = 0; i < 500; i++)
                prefixes[$"ADDON_{i}"] = 0;
        });
        var reader = Task.Run(() =>
        {
            for (int i = 0; i < 500; i++)
            {
                uint l = (uint)Language.Addon;
                string t = "DBM\ta\tb";
                string p = "";
                Assert.True(ChatPkt.CheckAddonPrefix(prefixes, ref l, ref t, ref p));
            }
        });
        await Task.WhenAll(writer, reader);
    }
}
