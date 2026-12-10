using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using BNetServer;
using Framework;
using Framework.Constants;
using Framework.Realm;
using Framework.Web;
using HermesProxy.Auth;
using HermesProxy.Enums;
using HermesProxy.World;
using HermesProxy.World.Enums;
using HermesProxy.World.Server;
using HermesProxy.World.Server.Packets;
using Xunit;
using AuthResult = HermesProxy.Auth.AuthResult;

namespace HermesProxy.Tests;

public class AuditB1NetAuthTests
{
    public AuditB1NetAuthTests()
    {
        if (Settings.ClientBuild == ClientVersionBuild.Zero)
            Settings.ClientBuild = ClientVersionBuild.V1_14_2_42597;
        if (Settings.ServerBuild == ClientVersionBuild.Zero)
            Settings.ServerBuild = ClientVersionBuild.V1_12_1_5875;
    }
    // --- B1-10: HttpHelper.CreateResponse & ParseRequest ---
    [Fact]
    public void HttpHelper_CreateResponse_UsesUtf8ByteLengthAndCrlf()
    {
        string body = "{\"msg\":\"héllo 日本語\"}";
        int expectedByteLen = Encoding.UTF8.GetByteCount(body);
        Assert.NotEqual(body.Length, expectedByteLen);

        byte[] raw = HttpHelper.CreateResponse(HttpCode.Ok, body, closeConnection: true);
        string text = Encoding.UTF8.GetString(raw);

        Assert.Contains($"Content-Length: {expectedByteLen}\r\n", text, StringComparison.Ordinal);
        Assert.Contains("Connection: close\r\n", text, StringComparison.Ordinal);
        Assert.Contains("\r\n\r\n" + body, text, StringComparison.Ordinal);
    }

    [Fact]
    public void HttpHelper_ParseRequest_HandlesDuplicateHeadersColonValuesMultilineBodyAndInvalidInput()
    {
        Assert.Null(HttpHelper.ParseRequest(null, 0));
        Assert.Null(HttpHelper.ParseRequest(Array.Empty<byte>(), 0));
        Assert.Null(HttpHelper.ParseRequest(Encoding.UTF8.GetBytes("BADLINE\r\n\r\n"), 11));
        Assert.Null(HttpHelper.ParseRequest(Encoding.UTF8.GetBytes("POST /login HTTP/1.1\r\nContent-Length: abc\r\n\r\n{}"), 47));

        string req = "POST /bnetserver/login/ HTTP/1.1\r\n" +
                     "Host: localhost:8081\r\n" +
                     "Accept-Language: en-US\r\n" +
                     "accept-language: de-DE\r\n" +
                     "Content-Length: 18\r\n" +
                     "\r\n" +
                     "{\n\"key\":\"val:1\"\n}\n";
        byte[] bytes = Encoding.UTF8.GetBytes(req);
        HttpHeader parsed = HttpHelper.ParseRequest(bytes, bytes.Length);

        Assert.NotNull(parsed);
        Assert.Equal("POST", parsed.Method);
        Assert.Equal("/bnetserver/login/", parsed.Path);
        Assert.Equal("localhost:8081", parsed.Host);
        Assert.Equal("de-DE", parsed.AcceptLanguage);
        Assert.Equal(18, parsed.ContentLength);
        Assert.Equal("{\n\"key\":\"val:1\"\n}\n", parsed.Content);
    }

    // --- B1-11: AuthClient fixed-width LE & TCP framing ---
    [Fact]
    public void AuthClient_ToFixedLittleEndian_ZeroPadsHighZeroByte()
    {
        // A 31-byte value whose 32nd byte (MSB in little-endian) is 0x00.
        byte[] raw31 = new byte[31];
        raw31[0] = 0x42;
        raw31[30] = 0x7F;
        var bi = new BigInteger(raw31, isUnsigned: true, isBigEndian: false);

        byte[] fixed32 = AuthClient.ToFixedLittleEndian(bi, 32);
        Assert.Equal(32, fixed32.Length);
        Assert.Equal(0x42, fixed32[0]);
        Assert.Equal(0x7F, fixed32[30]);
        Assert.Equal(0x00, fixed32[31]);
    }

    [Fact]
    public void AuthClient_TryExtractAuthFrame_ReassemblesFragmentedRealmListAndChallenge()
    {
        // Build a REALM_LIST frame: op(1) + uint16 size(2) + payload(size)
        byte[] realmFrame = new byte[1 + 2 + 10];
        realmFrame[0] = (byte)AuthCommand.REALM_LIST;
        BinaryPrimitives.WriteUInt16LittleEndian(realmFrame.AsSpan(1, 2), 10);
        for (int i = 0; i < 10; i++)
            realmFrame[3 + i] = (byte)(0xA0 + i);

        var buf = new List<byte>();
        // Feed first 5 bytes — incomplete
        buf.AddRange(realmFrame[..5]);
        Assert.False(AuthClient.TryExtractAuthFrame(buf, out _));

        // Feed remaining bytes — complete
        buf.AddRange(realmFrame[5..]);
        Assert.True(AuthClient.TryExtractAuthFrame(buf, out byte[] extracted));
        Assert.Equal(realmFrame, extracted);
        Assert.Empty(buf);

        // Build an error LOGON_CHALLENGE frame: op(1) + unk(1) + error(1)
        buf.AddRange(new byte[] { (byte)AuthCommand.LOGON_CHALLENGE, 0x00 });
        Assert.False(AuthClient.TryExtractAuthFrame(buf, out _));
        buf.Add((byte)AuthResult.FAIL_UNKNOWN_ACCOUNT);
        Assert.True(AuthClient.TryExtractAuthFrame(buf, out byte[] errFrame));
        Assert.Equal(3, errFrame.Length);
        Assert.Empty(buf);
    }

    // --- B1-4: BnetSessionTicketStorage single-use consumption & RemoveSession ---
    [Fact]
    public void BnetSessionTicketStorage_SingleUseConsumptionAndValueSafeRemoval()
    {
        string user = "audit_b1_user_" + Guid.NewGuid().ToString("N");
        string ticket = "TC-" + Guid.NewGuid().ToString("N");
        ulong connectKey = 0x123456789ABCDEF0UL;

        var session1 = new GlobalSessionData { Username = user, LoginTicket = ticket };
        var session2 = new GlobalSessionData { Username = user, LoginTicket = ticket };

        try
        {
            BnetSessionTicketStorage.AddNewSessionByTicket(ticket, session1);
            Assert.True(BnetSessionTicketStorage.TryConsumeSessionByTicket(ticket, out var consumed));
            Assert.Same(session1, consumed);
            // Replay must fail
            Assert.False(BnetSessionTicketStorage.TryConsumeSessionByTicket(ticket, out _));

            BnetSessionTicketStorage.AddNewSessionByKey(connectKey, session1);
            Assert.True(BnetSessionTicketStorage.TryConsumeSessionByKey(connectKey, out var keySession));
            Assert.Same(session1, keySession);
            Assert.False(BnetSessionTicketStorage.TryConsumeSessionByKey(connectKey, out _));

            // Replacing user with session2 and calling RemoveSession(session1) must NOT evict session2
            BnetSessionTicketStorage.AddNewSessionByName(user, session1);
            BnetSessionTicketStorage.AddNewSessionByName(user, session2);
            BnetSessionTicketStorage.RemoveSession(session1);
            Assert.True(BnetSessionTicketStorage.SessionsByName.TryGetValue(user, out var active));
            Assert.Same(session2, active);
        }
        finally
        {
            BnetSessionTicketStorage.RemoveSession(session1);
            BnetSessionTicketStorage.RemoveSession(session2);
        }
    }

    // --- B1-8 & B1-16: AccountDataPathHelper & AccountMetaDataManager ---
    [Fact]
    public void AccountDataPathHelper_SanitizesTraversalSegments()
    {
        string root = Path.GetFullPath("AccountData");
        string resolved = AccountDataPathHelper.ResolveSafeDirectory("../../etc", "..\\evil", "char:name");
        string topCreated = Path.Combine(root, AccountDataPathHelper.SanitizeSegment("../../etc"));
        try
        {
            Assert.StartsWith(root, resolved, StringComparison.Ordinal);
            Assert.DoesNotContain("..", Path.GetRelativePath(root, resolved), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(topCreated))
                Directory.Delete(topCreated, recursive: true);
        }
    }

    [Fact]
    public void AccountMetaDataManager_LastSelectedCharacterRoundTripsWithoutSwappingFields()
    {
        string account = "audit_b1_meta_" + Guid.NewGuid().ToString("N");
        string dir = AccountDataPathHelper.ResolveSafeDirectory(account);
        try
        {
            var mgr = new AccountMetaDataManager(account);
            // Missing completed quests file must not throw
            mgr.MarkQuestAsNotCompleted("RealmOne", "Hero", 123);

            ulong expectedGuid = 42UL;
            long expectedTime = 1700001234L;
            mgr.SaveLastSelectedCharacter("RealmOne", "Hero", expectedGuid, expectedTime);

            var loaded = mgr.GetLastSelectedCharacter();
            Assert.True(loaded.HasValue);
            Assert.Equal("RealmOne", loaded.Value.realmName);
            Assert.Equal("Hero", loaded.Value.charName);
            Assert.Equal(expectedGuid, loaded.Value.charLowerGuid);
            Assert.Equal(expectedTime, loaded.Value.lastLoginUnixSec);
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    // --- B1-17 & A3: GlobalSessionData bounds & non-aliasing ---
    [Fact]
    public void GlobalSessionData_ArenaInspectNonAliasing_GuildRankBounds_ItemBuyCountClamped()
    {
        var session = new GlobalSessionData();
        var guid = WowGuid128.Create(HighGuidType703.Player, 100);

        session.GameState.StoreArenaTeamDataForPlayer(guid, 0, new ArenaTeamInspectData { TeamRating = 1500 });
        session.GameState.StoreArenaTeamDataForPlayer(guid, 1, new ArenaTeamInspectData { TeamRating = 1800 });
        // Out-of-range slot must be ignored safely
        session.GameState.StoreArenaTeamDataForPlayer(guid, 9, new ArenaTeamInspectData { TeamRating = 2500 });

        Assert.True(session.GameState.PlayerArenaTeams.TryGetValue(guid, out var teams));
        Assert.Equal(3, teams.Length);
        Assert.NotSame(teams[0], teams[1]);
        Assert.NotSame(teams[1], teams[2]);
        Assert.Equal(1500, teams[0].TeamRating);
        Assert.Equal(1800, teams[1].TeamRating);
        Assert.Equal(0, teams[2].TeamRating);
        Assert.Equal(0, session.GameState.GetArenaTeamDataForPlayer(guid, 9).TeamRating);

        session.StoreGuildRankNames(7, new List<string> { "Guild Master", "Officer" });
        Assert.Equal("Officer", session.GetGuildRankNameById(7, 1));
        Assert.Equal("Rank 5", session.GetGuildRankNameById(7, 5));

        session.GameState.SetItemBuyCount(999, 0);
        Assert.Equal(1u, session.GameState.GetItemBuyCount(999));
    }

    // --- B1-18: RealmManager NormalizedName & UpdateRealms atomic upsert ---
    [Fact]
    public void RealmManager_AddRealmSetsNormalizedNameAndUpdateRealmsPrunesWithoutClearingActiveRealms()
    {
        var manager = new RealmManager();
        var realmId1 = new RealmId(1, 1, 1);
        var realmId2 = new RealmId(1, 1, 2);

        manager.AddRealm(1, "My Test Realm", "127.0.0.1", 8085, RealmType.Normal, RealmFlags.None, 0, 1, 1.0f);
        Realm r1 = manager.GetRealm(realmId1);
        Assert.NotNull(r1);
        Assert.Equal("MyTestRealm", r1.NormalizedName);

        manager.AddRealm(2, "Old Realm", "127.0.0.1", 8086, RealmType.Normal, RealmFlags.None, 0, 1, 1.0f);
        var updatedList = new List<RealmInfo>
        {
            new RealmInfo
            {
                ID = 1,
                Name = "My Test Realm",
                Address = "127.0.0.1",
                Port = 8085,
                Type = RealmType.Normal,
                Flags = RealmFlags.None,
                CharacterCount = 3,
                Timezone = 1,
                Population = 2.0f
            }
        };

        manager.UpdateRealms(updatedList);
        Assert.NotNull(manager.GetRealm(realmId1));
        Assert.Equal("MyTestRealm", manager.GetRealm(realmId1).NormalizedName);
        Assert.Equal(3, manager.GetRealm(realmId1).CharacterCount);
        Assert.Null(manager.GetRealm(realmId2));
    }
}
