using BNetServer;
using HermesProxy.Auth;
using HermesProxy.World;
using HermesProxy.World.Client;
using HermesProxy.World.Enums;
using HermesProxy.World.Objects;
using HermesProxy.World.Server;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Framework.Realm;
using HermesProxy.World.Server.Packets;
using ArenaTeamInspectData = HermesProxy.World.Server.Packets.ArenaTeamInspectData;

namespace HermesProxy
{
    public class PlayerCache
    {
        public string? Name;
        public Race RaceId = Race.None;
        public Class ClassId = Class.None;
        public Gender SexId = Gender.None;
        public byte Level = 0;
    }

    public class OwnCharacterInfo : PlayerCache
    {
        public WowGuid128 AccountId;
        public WowGuid128 CharacterGuid;
        public Realm Realm;
        public ulong LastLoginUnixSec;
    }

    public class TradeSession
    {
        public static uint GlobalTradeIdCounter; // Fallback for pre 2.0.0 servers
        public uint TradeId;

        public WowGuid128 Partner;
        public WowGuid128 PartnerAccount;

        public uint ClientStateIndex = 1; // incremented for every update on our side
        public uint ServerStateIndex = 1; // incremented by any trade action
    }

    public class GameSessionData
    {
        public bool HasWsgHordeFlagCarrier;
        public bool HasWsgAllyFlagCarrier;
        public bool ChannelDisplayList;
        public bool ShowPlayedTime;
        public bool IsInFarSight;
        public bool IsInTaxiFlight;
        public bool IsWaitingForTaxiStart;
        public bool IsWaitingForNewWorld;
        public bool IsWaitingForWorldPortAck;
        public bool IsFirstEnterWorld;
        public bool IsConnectedToInstance;
        public Queue<ServerPacket> PendingUninstancedPackets = new(); // Here packets are queued while IsConnectedToInstance = false;
        public bool IsInWorld;
        public uint? CurrentMapId;
        public uint CurrentZoneId;
        public uint CurrentTaxiNode;
        public List<byte> UsableTaxiNodes = new();
        public uint PendingTransferMapId;
        public uint LastEnteredAreaTrigger;
        public uint LastDispellSpellId;
        public string LeftChannelName = "";
        public bool IsPassingOnLoot;
        public int GroupUpdateCounter;
        public uint GroupReadyCheckResponses;
        public World.Server.Packets.PartyUpdate[] CurrentGroups = new World.Server.Packets.PartyUpdate[2];
        public bool WeWantToLeaveGroup; // Only send kick message when we dont initiated the group-leave
        public List<OwnCharacterInfo> OwnCharacters = new();
        public WowGuid128 CurrentPlayerGuid;
        public long CurrentPlayerCreateTime;
        public OwnCharacterInfo CurrentPlayerInfo;
        public CurrentPlayerStorage CurrentPlayerStorage;
        public uint CurrentGuildCreateTime;
        public uint CurrentGuildNumAccounts;
        public WowGuid128 CurrentInteractedWithNPC;
        public WowGuid128 CurrentInteractedWithGO;
        public uint LastWhoRequestId;
        public WowGuid128 CurrentPetGuid;
        public uint[] CurrentArenaTeamIds = new uint[3];
        public readonly object CastStateLock = new();
        public ClientCastRequest CurrentClientNormalCast;  // regular spell casts
        public ClientCastRequest CurrentClientSpecialCast; // next melee or auto repeat spells
        public ClientCastRequest CurrentClientPetCast;
        public List<ClientCastRequest> PendingClientCasts = new List<ClientCastRequest>();
        public List<ClientCastRequest> PendingClientPetCasts = new List<ClientCastRequest>();
        public WowGuid64 LastLootTargetGuid;
        public List<WowGuid128> MasterLootPlayersList = new();
        public List<WowGuid128> MasterLootPlayersListSent = new();
        public List<int> ActionButtons = new();
        public Dictionary<WowGuid128, Dictionary<byte, int>> UnitAuraDurationUpdateTime = new();
        public Dictionary<WowGuid128, Dictionary<byte, int>> UnitAuraDurationLeft = new();
        public Dictionary<WowGuid128, Dictionary<byte, int>> UnitAuraDurationFull = new();
        public Dictionary<WowGuid128, Dictionary<byte, WowGuid128>> UnitAuraCaster = new();
        public ConcurrentDictionary<WowGuid128, PlayerCache> CachedPlayers = new();
        public HashSet<WowGuid128> IgnoredPlayers = new();
        public ConcurrentDictionary<WowGuid128, uint> PlayerGuildIds = new();
        public readonly object ObjectCacheLock = new();
        public Dictionary<WowGuid128, Dictionary<int, UpdateField>> ObjectCacheLegacy = new();
        public Dictionary<WowGuid128, UpdateFieldsArray> ObjectCacheModern = new();
        public ConcurrentDictionary<WowGuid128, ObjectType> OriginalObjectTypes = new();
        public Dictionary<WowGuid128, uint[]> ItemGems = new();
        public ConcurrentDictionary<uint, Class> CreatureClasses = new();
        public ConcurrentDictionary<string, int> ChannelIds = new();
        public ConcurrentDictionary<uint, uint> ItemBuyCount = new();
        public ConcurrentDictionary<uint, uint> RealSpellToLearnSpell = new();
        public ConcurrentDictionary<uint, ArenaTeamData> ArenaTeams = new();
        public World.Server.Packets.MailListResult PendingMailListPacket;
        public HashSet<uint> RequestedItemTextIds = new HashSet<uint>();
        public Dictionary<uint, string> ItemTexts = new Dictionary<uint, string>();
        public ConcurrentDictionary<uint, uint> BattleFieldQueueTypes = new();
        public ConcurrentDictionary<uint, long> BattleFieldQueueTimes = new();
        public ConcurrentDictionary<uint, byte> BattleFieldQueueArenaSizes = new();
        public volatile uint ActiveBattleFieldQueueSlot;
        public Dictionary<uint, uint> DailyQuestsDone = new Dictionary<uint, uint>();
        public HashSet<WowGuid128> FlagCarrierGuids = new HashSet<WowGuid128>();
        public Dictionary<WowGuid64, ushort> ObjectSpawnCount = new Dictionary<WowGuid64, ushort>();
        public HashSet<WowGuid64> DespawnedGameObjects = new();
        public HashSet<WowGuid128> HunterPetGuids = new HashSet<WowGuid128>();
        public ConcurrentDictionary<WowGuid128, ArenaTeamInspectData[]> PlayerArenaTeams = new();
        public ConcurrentDictionary<string, byte> AddonPrefixes = new();
        public Dictionary<byte, Dictionary<byte, int>> FlatSpellMods = new Dictionary<byte, Dictionary<byte, int>>();
        public Dictionary<byte, Dictionary<byte, int>> PctSpellMods = new Dictionary<byte, Dictionary<byte, int>>();
        public Dictionary<WowGuid128, Dictionary<uint, WowGuid128>> LastAuraCasterOnTarget = new Dictionary<WowGuid128, Dictionary<uint, WowGuid128>>();
        public TradeSession? CurrentTrade = null;
        public HashSet<uint> RequestedItemHotfixes = new HashSet<uint>();
        public HashSet<uint> RequestedItemSparseHotfixes = new HashSet<uint>();

        private GameSessionData()
        {
            
        }

        public static GameSessionData CreateNewGameSessionData(GlobalSessionData globalSession)
        {
            var self = new GameSessionData();
            self.CurrentPlayerStorage = new CurrentPlayerStorage(globalSession);
            return self;
        }
        
        public uint GetCurrentGroupSize()
        {
            var group = GetCurrentGroup();
            if (group == null)
                return 0;

            // Don't count self.
            return (uint)(group.PlayerList.Count > 1 ? group.PlayerList.Count - 1 : 0);
        }
        public WowGuid128 GetCurrentGroupLeader()
        {
            var group = GetCurrentGroup();
            if (group == null)
                return WowGuid128.Empty;

            return group.LeaderGUID;
        }
        public LootMethod GetCurrentLootMethod()
        {
            var group = GetCurrentGroup();
            if (group == null)
                return LootMethod.FreeForAll;

            return group.LootSettings.Method;
        }
        public WowGuid128 GetCurrentGroupGuid()
        {
            var group = GetCurrentGroup();
            if (group == null)
                return WowGuid128.Empty;

            return group.PartyGUID;
        }
        public World.Server.Packets.PartyUpdate GetCurrentGroup()
        {
            return CurrentGroups[GetCurrentPartyIndex()];
        }
        public sbyte GetCurrentPartyIndex()
        {
            return (sbyte)(IsInBattleground() ? 1 : 0);
        }
        public byte GetItemSpellSlot(WowGuid128 guid, uint spellId)
        {
            int OBJECT_FIELD_ENTRY = LegacyVersion.GetUpdateField(ObjectField.OBJECT_FIELD_ENTRY);
            if (OBJECT_FIELD_ENTRY < 0)
                return 0;

            uint itemId;
            lock (ObjectCacheLock)
            {
                if (!ObjectCacheLegacy.TryGetValue(guid, out var updates) || updates == null ||
                    !updates.TryGetValue(OBJECT_FIELD_ENTRY, out var entryField))
                    return 0;

                itemId = entryField.UInt32Value;
            }
            return GameData.GetItemEffectSlot(itemId, spellId);
        }
        public uint GetItemId(WowGuid128 guid)
        {
            int OBJECT_FIELD_ENTRY = LegacyVersion.GetUpdateField(ObjectField.OBJECT_FIELD_ENTRY);
            if (OBJECT_FIELD_ENTRY < 0)
                return 0;

            lock (ObjectCacheLock)
            {
                if (!ObjectCacheLegacy.TryGetValue(guid, out var updates) || updates == null ||
                    !updates.TryGetValue(OBJECT_FIELD_ENTRY, out var entryField))
                    return 0;

                return entryField.UInt32Value;
            }
        }
        public void SetFlatSpellMod(byte spellMod, byte spellMask, int amount)
        {
            if (FlatSpellMods.ContainsKey(spellMod))
            {
                if (FlatSpellMods[spellMod].ContainsKey(spellMask))
                {
                    FlatSpellMods[spellMod][spellMask] = amount;

                }
                else
                {
                    FlatSpellMods[spellMod].Add(spellMask, amount);
                }
            }
            else
            {
                Dictionary<byte, int> dict = new Dictionary<byte, int>();
                dict.Add(spellMask, amount);
                FlatSpellMods.Add(spellMod, dict);
            }
        }
        public void SetPctSpellMod(byte spellMod, byte spellMask, int amount)
        {
            if (PctSpellMods.ContainsKey(spellMod))
            {
                if (PctSpellMods[spellMod].ContainsKey(spellMask))
                {
                    PctSpellMods[spellMod][spellMask] = amount;

                }
                else
                {
                    PctSpellMods[spellMod].Add(spellMask, amount);
                }
            }
            else
            {
                Dictionary<byte, int> dict = new Dictionary<byte, int>();
                dict.Add(spellMask, amount);
                PctSpellMods.Add(spellMod, dict);
            }
        }
        public ArenaTeamInspectData GetArenaTeamDataForPlayer(WowGuid128 guid, byte slot)
        {
            if (slot >= 3)
                return new ArenaTeamInspectData();

            if (PlayerArenaTeams.TryGetValue(guid, out var teams) && teams[slot] != null)
                return teams[slot];

            return new ArenaTeamInspectData();
        }
        public void StoreArenaTeamDataForPlayer(WowGuid128 guid, byte slot, ArenaTeamInspectData team)
        {
            if (slot >= 3)
                return;

            var teams = PlayerArenaTeams.GetOrAdd(guid, _ => new[]
            {
                new ArenaTeamInspectData(),
                new ArenaTeamInspectData(),
                new ArenaTeamInspectData()
            });

            teams[slot] = team ?? new ArenaTeamInspectData();
        }
        public WowGuid64 GetInventorySlotItem(int slot)
        {
            int PLAYER_FIELD_INV_SLOT_HEAD = LegacyVersion.GetUpdateField(PlayerField.PLAYER_FIELD_INV_SLOT_HEAD);
            if (PLAYER_FIELD_INV_SLOT_HEAD >= 0 && CurrentPlayerGuid != null)
            {
                lock (ObjectCacheLock)
                {
                    if (ObjectCacheLegacy.TryGetValue(CurrentPlayerGuid, out var updates) && updates != null)
                        return updates.GetGuidValue(PLAYER_FIELD_INV_SLOT_HEAD + slot * 2).To64();
                }
            }
            return WowGuid64.Empty;
        }
        public ushort GetObjectSpawnCounter(WowGuid64 guid)
        {
            ushort count;
            if (ObjectSpawnCount.TryGetValue(guid, out count))
                return count;
            return 0;
        }
        public void IncrementObjectSpawnCounter(WowGuid64 guid)
        {
            if (ObjectSpawnCount.ContainsKey(guid))
                ObjectSpawnCount[guid]++;
            else
                ObjectSpawnCount.Add(guid, 0);
        }
        public void SetDailyQuestSlot(uint slot, uint questId)
        {
            if (DailyQuestsDone.ContainsKey(slot))
            {
                if (questId != 0)
                    DailyQuestsDone[slot] = questId;
                else
                    DailyQuestsDone.Remove(slot);
            }
            else if (questId != 0)
                DailyQuestsDone.Add(slot, questId);
        }
        public bool IsAlliancePlayer(WowGuid128 guid)
        {
            PlayerCache cache;
            if (CachedPlayers.TryGetValue(guid, out cache))
                return GameData.IsAllianceRace(cache.RaceId);
            return false;
        }
        public bool IsInBattleground()
        {
            if (CurrentMapId == null)
                return false;

            uint bgId = GameData.GetBattlegroundIdFromMapId((uint)CurrentMapId);
            if (bgId != 0)
            {
                // Only if we are properly queued for the BG.
                foreach (var queue in BattleFieldQueueTypes)
                {
                    if (LegacyVersion.RemovedInVersion(Enums.ClientVersionBuild.V2_0_1_6180))
                    {
                        if (queue.Value == CurrentMapId)
                            return true;
                    }
                    else
                    {
                        if (queue.Value == bgId)
                            return true;
                    }
                }
            }

            return false;
        }
        public long GetBattleFieldQueueTime(uint queueSlot)
        {
            return BattleFieldQueueTimes.GetOrAdd(queueSlot, _ => Time.UnixTime);
        }
        public void StoreBattleFieldQueueType(uint queueSlot, uint mapOrBgId)
        {
            BattleFieldQueueTypes[queueSlot] = mapOrBgId;
        }
        public uint GetBattleFieldQueueType(uint queueSlot)
        {
            return BattleFieldQueueTypes.TryGetValue(queueSlot, out uint mapOrBgId) ? mapOrBgId : 0;
        }
        public void StoreBattleFieldQueueArenaSize(uint queueSlot, byte arenaTeamSize)
        {
            BattleFieldQueueArenaSizes[queueSlot] = arenaTeamSize;
        }
        public byte GetBattleFieldQueueArenaSize(uint queueSlot)
        {
            return BattleFieldQueueArenaSizes.TryGetValue(queueSlot, out byte arenaTeamSize) ? arenaTeamSize : (byte)0;
        }
        public void StoreAuraDurationLeft(WowGuid128 guid, byte slot, int duration, int currentTime)
        {
            if (UnitAuraDurationLeft.ContainsKey(guid))
            {
                if (UnitAuraDurationLeft[guid].ContainsKey(slot))
                    UnitAuraDurationLeft[guid][slot] = duration;
                else
                    UnitAuraDurationLeft[guid].Add(slot, duration);
            }
            else
            {
                Dictionary<byte, int> dict = new Dictionary<byte, int>();
                dict.Add(slot, duration);
                UnitAuraDurationLeft.Add(guid, dict);
            }

            if (UnitAuraDurationUpdateTime.ContainsKey(guid))
            {
                if (UnitAuraDurationUpdateTime[guid].ContainsKey(slot))
                    UnitAuraDurationUpdateTime[guid][slot] = currentTime;
                else
                    UnitAuraDurationUpdateTime[guid].Add(slot, currentTime);
            }
            else
            {
                Dictionary<byte, int> dict = new Dictionary<byte, int>();
                dict.Add(slot, currentTime);
                UnitAuraDurationUpdateTime.Add(guid, dict);
            }
        }
        public void StoreAuraDurationFull(WowGuid128 guid, byte slot, int duration)
        {
            if (UnitAuraDurationFull.ContainsKey(guid))
            {
                if (UnitAuraDurationFull[guid].ContainsKey(slot))
                    UnitAuraDurationFull[guid][slot] = duration;
                else
                    UnitAuraDurationFull[guid].Add(slot, duration);
            }
            else
            {
                Dictionary<byte, int> dict = new Dictionary<byte, int>();
                dict.Add(slot, duration);
                UnitAuraDurationFull.Add(guid, dict);
            }
        }
        public void ClearAuraDuration(WowGuid128 guid, byte slot)
        {
            if (UnitAuraDurationUpdateTime.ContainsKey(guid) &&
                UnitAuraDurationUpdateTime[guid].ContainsKey(slot))
                UnitAuraDurationUpdateTime[guid].Remove(slot);

            if (UnitAuraDurationLeft.ContainsKey(guid) &&
                UnitAuraDurationLeft[guid].ContainsKey(slot))
                UnitAuraDurationLeft[guid].Remove(slot);

            if (UnitAuraDurationFull.ContainsKey(guid) &&
                UnitAuraDurationFull[guid].ContainsKey(slot))
                UnitAuraDurationFull[guid].Remove(slot);
        }
        public void GetAuraDuration(WowGuid128 guid, byte slot, out int left, out int full)
        {
            if (UnitAuraDurationLeft.ContainsKey(guid) &&
                UnitAuraDurationLeft[guid].ContainsKey(slot))
                left = UnitAuraDurationLeft[guid][slot];
            else
                left = -1;

            if (UnitAuraDurationFull.ContainsKey(guid) &&
                UnitAuraDurationFull[guid].ContainsKey(slot))
                full = UnitAuraDurationFull[guid][slot];
            else
                full = left;

            if (left > 0 &&
                UnitAuraDurationUpdateTime.ContainsKey(guid) &&
                UnitAuraDurationUpdateTime[guid].ContainsKey(slot))
                left = left - (System.Environment.TickCount - UnitAuraDurationUpdateTime[guid][slot]);
        }
        public void StoreAuraCaster(WowGuid128 target, byte slot, WowGuid128 caster)
        {
            if (UnitAuraCaster.ContainsKey(target))
            {
                if (UnitAuraCaster[target].ContainsKey(slot))
                    UnitAuraCaster[target][slot] = caster;
                else
                    UnitAuraCaster[target].Add(slot, caster);
            }
            else
            {
                Dictionary<byte, WowGuid128> dict = new Dictionary<byte, WowGuid128>();
                dict.Add(slot, caster);
                UnitAuraCaster.Add(target, dict);
            }
        }
        public void ClearAuraCaster(WowGuid128 guid, byte slot)
        {
            if (UnitAuraCaster.ContainsKey(guid) &&
                UnitAuraCaster[guid].ContainsKey(slot))
                UnitAuraCaster[guid].Remove(slot);
        }
        public WowGuid128 GetAuraCaster(WowGuid128 target, byte slot)
        {
            if (UnitAuraCaster.ContainsKey(target) &&
                UnitAuraCaster[target].ContainsKey(slot))
                return UnitAuraCaster[target][slot];

            return null;
        }
        public WowGuid128 GetAuraCaster(WowGuid128 target, byte slot, uint spellId)
        {
            WowGuid128 caster = GetAuraCaster(target, slot);
            if (caster == null)
            {
                caster = GetLastAuraCasterOnTarget(target, spellId);
                if (caster != null)
                    StoreAuraCaster(target, slot, caster);
            }

            return caster;
        }
        public void StoreLastAuraCasterOnTarget(WowGuid128 target, uint spellId, WowGuid128 caster)
        {
            if (LastAuraCasterOnTarget.ContainsKey(target))
            {
                if (LastAuraCasterOnTarget[target].ContainsKey(spellId))
                    LastAuraCasterOnTarget[target][spellId] = caster;
                else
                    LastAuraCasterOnTarget[target].Add(spellId, caster);
            }
            else
            {
                Dictionary<uint, WowGuid128> casterDict = new Dictionary<uint, WowGuid128>();
                casterDict.Add(spellId, caster);
                LastAuraCasterOnTarget.Add(target, casterDict);
            }
        }
        public WowGuid128 GetLastAuraCasterOnTarget(WowGuid128 target, uint spellId)
        {
            if (LastAuraCasterOnTarget.ContainsKey(target))
            {
                WowGuid128 caster;
                if (LastAuraCasterOnTarget[target].TryGetValue(spellId, out caster))
                {
                    LastAuraCasterOnTarget[target].Remove(spellId);
                    return caster;
                }
            }
            
            return null;
        }
        public void StorePlayerGuildId(WowGuid128 guid, uint guildId)
        {
            PlayerGuildIds[guid] = guildId;
        }
        public uint GetPlayerGuildId(WowGuid128 guid)
        {
            return PlayerGuildIds.TryGetValue(guid, out uint guildId) ? guildId : 0;
        }
        public uint[] GetGemsForItem(WowGuid128 guid)
        {
            if (ItemGems.ContainsKey(guid))
                return ItemGems[guid];
            return null;
        }
        public void SaveGemsForItem(WowGuid128 guid, uint?[] gems)
        {
            uint[] existing;
            if (ItemGems.ContainsKey(guid))
                existing = ItemGems[guid];
            else
            {
                existing = new uint[ItemConst.MaxGemSockets];
                ItemGems.Add(guid, existing);
            }

            for (int i = 0; i < ItemConst.MaxGemSockets; i++)
            {
                if (gems[i] != null)
                    existing[i] = (uint)gems[i];
            }
        }
        public WowGuid128 GetPetGuidByNumber(uint petNumber)
        {
            lock (ObjectCacheLock)
            {
                foreach (var itr in ObjectCacheModern)
                {
                    if (itr.Key.GetHighType() == HighGuidType.Pet &&
                        itr.Key.GetEntry() == petNumber)
                        return itr.Key;
                }
            }
            return null;
        }
        public void StoreOriginalObjectType(WowGuid128 guid, ObjectType type)
        {
            OriginalObjectTypes[guid] = type;
        }
        public ObjectType GetOriginalObjectType(WowGuid128 guid)
        {
            if (OriginalObjectTypes.TryGetValue(guid, out ObjectType type))
                return type;

            return guid.GetObjectType();
        }
        public void StoreRealSpell(uint realSpellId, uint learnSpellId)
        {
            RealSpellToLearnSpell[realSpellId] = learnSpellId;
        }
        public uint GetLearnSpellFromRealSpell(uint spellId)
        {
            if (RealSpellToLearnSpell.TryGetValue(spellId, out uint learnSpellId))
                return learnSpellId;

            return spellId;
        }
        public void StoreCreatureClass(uint entry, Class classId)
        {
            CreatureClasses[entry] = classId;
        }
        public void SetItemBuyCount(uint itemId, uint buyCount)
        {
            ItemBuyCount[itemId] = buyCount == 0 ? 1u : buyCount;
        }
        public uint GetItemBuyCount(uint itemId)
        {
            if (ItemBuyCount.TryGetValue(itemId, out uint count) && count > 0)
                return count;

            return 1;
        }
        public void SetChannelId(string name, int id)
        {
            if (name == null)
                return;

            ChannelIds[name] = id;
        }
        public string GetChannelName(int id)
        {
            foreach (var itr in ChannelIds)
            {
                if (itr.Value == id)
                    return itr.Key;
            }
            return "";
        }

        public string GetPlayerName(WowGuid128 guid)
        {
            if (CachedPlayers.TryGetValue(guid, out PlayerCache cached) && cached?.Name != null)
                return cached.Name;
            return "";
        }

        public WowGuid128? GetPlayerGuidByName(string name)
        {
            if (string.IsNullOrEmpty(name))
                return null;

            name = name.Trim().Replace("\0", "");
            foreach (var player in CachedPlayers)
            {
                if (player.Value.Name == name && !WowGuid128.IsUnknownPlayerGuid(player.Key))
                    return player.Key;
            }
            return null;
        }

        public void UpdatePlayerCache(WowGuid128 guid, PlayerCache data)
        {
            if (data == null)
                return;

            if (data.Name != null)
                data.Name = data.Name.Trim().Replace("\0", "");

            CachedPlayers.AddOrUpdate(guid, data, (_, existing) =>
            {
                if (!string.IsNullOrEmpty(data.Name))
                    existing.Name = data.Name;
                if (data.RaceId != Race.None)
                    existing.RaceId = data.RaceId;
                if (data.ClassId != Class.None)
                    existing.ClassId = data.ClassId;
                if (data.SexId != Gender.None)
                    existing.SexId = data.SexId;
                if (data.Level != 0)
                    existing.Level = data.Level;
                return existing;
            });
        }

        public Class GetUnitClass(WowGuid128 guid)
        {
            if (CachedPlayers.TryGetValue(guid, out PlayerCache player))
                return player.ClassId;

            if (CreatureClasses.TryGetValue(guid.GetEntry(), out Class creatureClass))
                return creatureClass;

            return Class.Warrior;
        }

        public int GetLegacyFieldValueInt32<T>(WowGuid128 guid, T field)
        {
            int fieldIndex = LegacyVersion.GetUpdateField(field);
            if (fieldIndex < 0)
                return 0;

            lock (ObjectCacheLock)
            {
                if (ObjectCacheLegacy.TryGetValue(guid, out var updates) &&
                    updates != null &&
                    updates.TryGetValue(fieldIndex, out var updateField))
                    return updateField.Int32Value;
            }

            return 0;
        }

        public uint GetLegacyFieldValueUInt32<T>(WowGuid128 guid, T field)
        {
            int fieldIndex = LegacyVersion.GetUpdateField(field);
            if (fieldIndex < 0)
                return 0;

            lock (ObjectCacheLock)
            {
                if (ObjectCacheLegacy.TryGetValue(guid, out var updates) &&
                    updates != null &&
                    updates.TryGetValue(fieldIndex, out var updateField))
                    return updateField.UInt32Value;
            }

            return 0;
        }

        public float GetLegacyFieldValueFloat<T>(WowGuid128 guid, T field)
        {
            int fieldIndex = LegacyVersion.GetUpdateField(field);
            if (fieldIndex < 0)
                return 0;

            lock (ObjectCacheLock)
            {
                if (ObjectCacheLegacy.TryGetValue(guid, out var updates) &&
                    updates != null &&
                    updates.TryGetValue(fieldIndex, out var updateField))
                    return updateField.FloatValue;
            }

            return 0;
        }

        public Dictionary<int, UpdateField> GetCachedObjectFieldsLegacy(WowGuid128 guid)
        {
            lock (ObjectCacheLock)
            {
                if (ObjectCacheLegacy.TryGetValue(guid, out var dict))
                    return dict;
            }
            return null;
        }

        public UpdateFieldsArray GetCachedObjectFieldsModern(WowGuid128 guid)
        {
            lock (ObjectCacheLock)
            {
                if (ObjectCacheModern.TryGetValue(guid, out var array))
                    return array;
            }
            return null;
        }
    }

    public class ClientCastRequest
    {
        public bool HasStarted;
        public uint SpellId;
        public uint SpellXSpellVisualId;
        public long Timestamp;
        public WowGuid128 ClientGUID;
        public WowGuid128 ServerGUID;
        public WowGuid128 ItemGUID;
    }
    public class ArenaTeamData
    {
        public string Name;
        public uint TeamSize;
        public uint WeekPlayed;
        public uint WeekWins;
        public uint SeasonPlayed;
        public uint SeasonWins;
        public uint Rating;
        public uint Rank;
        public uint BackgroundColor;
        public uint EmblemStyle;
        public uint EmblemColor;
        public uint BorderStyle;
        public uint BorderColor;
    }
    public class GlobalSessionData
    {
        public BNetServer.Networking.AccountInfo AccountInfo;
        public BNetServer.Networking.GameAccountInfo GameAccountInfo;
        public string Username;
        public string LoginTicket;
        public long LoginTicketExpiry;
        public byte[] SessionKey;
        public string Locale;
        public string OS;
        public uint Build;
        public GameSessionData GameState;
        public volatile bool IsChangingRealm;
        
        public RealmId RealmId;
        public RealmManager RealmManager = new();
        public Realm? Realm => RealmManager.GetRealm(RealmId);

        public AccountMetaDataManager AccountMetaDataMgr;
        public AccountDataManager AccountDataMgr;

        public WorldSocket RealmSocket;
        public WorldSocket InstanceSocket;
        public AuthClient AuthClient;
        public WorldClient WorldClient;
        public SniffFile ModernSniff;

        public ConcurrentDictionary<string, WowGuid128> GuildsByName = new();
        public ConcurrentDictionary<uint, List<string>> GuildRanks = new();
        private readonly object _disconnectLock = new();

        public GlobalSessionData()
        {
            GameState = GameSessionData.CreateNewGameSessionData(this);
        }
        
        public void StoreGuildRankNames(uint guildId, List<string> ranks)
        {
            if (ranks == null)
                return;

            GuildRanks[guildId] = ranks;
        }
        public uint GetGuildRankIdByName(uint guildId, string name)
        {
            if (GuildRanks.TryGetValue(guildId, out var ranks) && ranks != null)
            {
                for (int i = 0; i < ranks.Count; i++)
                {
                    if (ranks[i] == name)
                        return (uint)i;
                }
            }
            return 0;
        }
        public string GetGuildRankNameById(uint guildId, byte rankId)
        {
            if (GuildRanks.TryGetValue(guildId, out var ranks) && ranks != null && rankId < ranks.Count)
                return ranks[rankId];

            return $"Rank {rankId}";
        }
        public void StoreGuildGuidAndName(WowGuid128 guid, string name)
        {
            if (name == null)
                return;

            GuildsByName[name] = guid;
        }
        public WowGuid128 GetGuildGuid(string name)
        {
            if (name == null)
                return WowGuid128.Empty;

            return GuildsByName.GetOrAdd(name, _ => WowGuid128.Create(HighGuidType703.Guild, (ulong)(GuildsByName.Count + 1)));
        }

        public WowGuid128 GetGameAccountGuidForPlayer(WowGuid128 playerGuid)
        {
            if (GameAccountInfo != null && GameState.OwnCharacters.Any(own => own.CharacterGuid == playerGuid))
                return WowGuid128.Create(HighGuidType703.WowAccount, GameAccountInfo.Id);
            else
                return WowGuid128.Create(HighGuidType703.WowAccount, playerGuid.GetCounter());
        }

        public WowGuid128 GetBnetAccountGuidForPlayer(WowGuid128 playerGuid)
        {
            if (AccountInfo != null && GameState.OwnCharacters.Any(own => own.CharacterGuid == playerGuid))
                return WowGuid128.Create(HighGuidType703.BNetAccount, AccountInfo.Id);
            else
                return WowGuid128.Create(HighGuidType703.BNetAccount, playerGuid.GetCounter());
        }

        public void OnRealmSwitchDisconnect()
        {
            SniffFile sniff;
            WorldClient worldClient;
            WorldSocket instanceSocket;

            lock (_disconnectLock)
            {
                sniff = ModernSniff;
                ModernSniff = null;
                worldClient = WorldClient;
                WorldClient = null;
                instanceSocket = InstanceSocket;
                InstanceSocket = null;
                GameState = GameSessionData.CreateNewGameSessionData(this);
            }

            sniff?.CloseFile();
            worldClient?.Disconnect();
            instanceSocket?.CloseSocket();
        }

        public void OnDisconnect()
        {
            SniffFile sniff;
            AuthClient authClient;
            WorldClient worldClient;
            WorldSocket realmSocket;
            WorldSocket instanceSocket;

            lock (_disconnectLock)
            {
                IsChangingRealm = false;
                sniff = ModernSniff;
                ModernSniff = null;
                authClient = AuthClient;
                AuthClient = null;
                worldClient = WorldClient;
                WorldClient = null;
                realmSocket = RealmSocket;
                RealmSocket = null;
                instanceSocket = InstanceSocket;
                InstanceSocket = null;
                GameState = GameSessionData.CreateNewGameSessionData(this);
            }

            BnetSessionTicketStorage.RemoveSession(this);
            sniff?.CloseFile();
            authClient?.Disconnect();
            worldClient?.Disconnect();
            realmSocket?.CloseSocket();
            instanceSocket?.CloseSocket();
        }

        public void SendHermesTextMessage(string message, bool isError = false)
        {
            var socket = InstanceSocket;
            if (socket != null)
            {
                var wholeMessage = new StringBuilder();
                wholeMessage.Append("|cFF111111[|r|cFF33DD22HermesProxy|r|cFF111111]|r ");
                if (isError)
                    wholeMessage.Append("|cFFFF0000");
                wholeMessage.Append(message);
                
                var chatPkt = new ChatPkt(this, ChatMessageTypeModern.System, wholeMessage.ToString());
                socket.SendPacket(chatPkt);
            }
        }
    }
}
