using HermesProxy.World.Enums;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Framework;
using Framework.Logging;

namespace HermesProxy.World.Server
{
    internal static class AccountDataPathHelper
    {
        public static string SanitizeSegment(string segment)
        {
            if (string.IsNullOrWhiteSpace(segment))
                return "_";

            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(segment.Length);
            foreach (char c in segment.Trim())
            {
                if (c == '/' || c == '\\' || c == ':' || c < 0x20 || Array.IndexOf(invalid, c) >= 0)
                    sb.Append('_');
                else
                    sb.Append(c);
            }

            string sanitized = sb.ToString();
            while (sanitized.Contains("..", StringComparison.Ordinal))
                sanitized = sanitized.Replace("..", "_", StringComparison.Ordinal);
            sanitized = sanitized.Trim('.');
            if (string.IsNullOrEmpty(sanitized))
                return "_";

            return sanitized;
        }

        public static string ResolveSafeDirectory(params string[] segments)
        {
            string root = Path.GetFullPath("AccountData");
            string rootPrefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;

            string current = root;
            foreach (string seg in segments)
                current = Path.Combine(current, SanitizeSegment(seg));

            string full = Path.GetFullPath(current);
            if (!full.StartsWith(rootPrefix, StringComparison.Ordinal) &&
                !string.Equals(full, root, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("AccountData path escaped base directory.");
            }

            if (!Directory.Exists(full))
                Directory.CreateDirectory(full);

            return full;
        }
    }

    public class AccountMetaDataManager
    {
        private const string LAST_CHARACTER_FILE = "last_character.txt";
        private const string CHARACTERS_ORDER_FILE = "characters_order.txt";
        private const string COMPLETED_QUESTS_FILE = "completed_quests.csv";
        private const string SETTINGS_FILE = "settings.json";

        private readonly string _accountName;

        private string GetAccountMetaDataDirectory()
        {
            return AccountDataPathHelper.ResolveSafeDirectory(_accountName);
        }

        private string GetAccountCharacterMetaDataDirectory(string realm, string characterName)
        {
            return AccountDataPathHelper.ResolveSafeDirectory(_accountName, realm, characterName);
        }

        public AccountMetaDataManager(string accountName)
        {
            _accountName = accountName;
        }

        public (string realmName, string charName, ulong charLowerGuid, long lastLoginUnixSec)? GetLastSelectedCharacter()
        {
            var path = Path.Combine(GetAccountMetaDataDirectory(), LAST_CHARACTER_FILE);
            if (!File.Exists(path))
                return null;

            var rawContent = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (string.IsNullOrEmpty(rawContent))
                return null;

            var content = rawContent.Split(',');
            if (content.Length != 4 ||
                !ulong.TryParse(content[2], out ulong charLowerGuid) ||
                !long.TryParse(content[3], out long lastLoginUnixSec))
            {
                Log.Print(LogType.Error, $"Invalid content in 'GetLastSelectedCharacter' for account '{_accountName}'");
                return null;
            }

            return (content[0], content[1], charLowerGuid, lastLoginUnixSec);
        }

        public void SaveLastSelectedCharacter(string realmName, string charName, ulong charLowerGuid, long lastLoginUnixSec)
        {
            var dir = GetAccountMetaDataDirectory();
            var path = Path.Combine(dir, LAST_CHARACTER_FILE);

            string safeRealm = (realmName ?? string.Empty).Replace(',', ' ').Replace('\r', ' ').Replace('\n', ' ');
            string safeChar = (charName ?? string.Empty).Replace(',', ' ').Replace('\r', ' ').Replace('\n', ' ');
            File.WriteAllText(path, $"{safeRealm},{safeChar},{charLowerGuid},{lastLoginUnixSec}", Encoding.UTF8);
            Log.Print(LogType.Debug, $"Saved last selected char in '{path}'");
        }

        public byte GetCharacterListPosition(string realmName, WowGuid128 charGuid)
        {
            var dir = GetAccountMetaDataDirectory();
            var path = Path.Combine(dir, CHARACTERS_ORDER_FILE);

            if (!File.Exists(path))
                return 0;

            List<string> charOrderList = File.ReadAllLines(path).ToList();
            foreach (var entry in charOrderList)
            {
                var charOrderInfo = entry.Split(',');
                if (charOrderInfo.Length < 3)
                    continue;

                string savedRealm = charOrderInfo[0];

                // skip different realm (not needed?)
                if (savedRealm != realmName)
                    continue;

                if (!byte.TryParse(charOrderInfo[1], out byte position) ||
                    !ulong.TryParse(charOrderInfo[2], out ulong guidLow))
                    continue;

                if (guidLow == charGuid.Low)
                    return position;
            }
            return 0;
        }

        public void SaveCharacterOrder(string realmName, Dictionary<ulong, byte> changedPositionsList, List<OwnCharacterInfo> allCharList)
        {
            var dir = GetAccountMetaDataDirectory();
            var path = Path.Combine(dir, CHARACTERS_ORDER_FILE);
            Dictionary<string, Dictionary<ulong, byte>> characterPositionsList = new Dictionary<string, Dictionary<ulong, byte>>();

            // add list from file
            if (File.Exists(path))
            {
                List<string> charOrderList = File.ReadAllLines(path).ToList();
                foreach (var entry in charOrderList)
                {
                    var charOrderInfo = entry.Split(',');
                    if (charOrderInfo.Length < 3)
                        continue;

                    string savedRealm = charOrderInfo[0];
                    if (!byte.TryParse(charOrderInfo[1], out byte position) ||
                        !ulong.TryParse(charOrderInfo[2], out ulong guidLow))
                        continue;

                    if (!characterPositionsList.ContainsKey(savedRealm))
                    {
                        Dictionary<ulong, byte> realmChars = new Dictionary<ulong, byte>();
                        characterPositionsList.Add(savedRealm, realmChars);
                    }

                    if (savedRealm == realmName)
                    {
                        // skip non existing characters
                        if (!allCharList.Any(own => own.CharacterGuid.Low == guidLow))
                            continue;

                        // change existing positions from file
                        if (changedPositionsList.TryGetValue(guidLow, out byte newPosition))
                        {
                            position = newPosition;
                        }
                    }

                    if (characterPositionsList.ContainsKey(savedRealm))
                        characterPositionsList[savedRealm][guidLow] = position;
                }
            }

            // add new positions
            if (!characterPositionsList.ContainsKey(realmName))
            {
                Dictionary<ulong, byte> realmChars = new Dictionary<ulong, byte>();
                characterPositionsList.Add(realmName, realmChars);
            }

            foreach (var changedPos in changedPositionsList)
            {
                if (characterPositionsList.ContainsKey(realmName))
                {
                    characterPositionsList[realmName][changedPos.Key] = changedPos.Value;
                }
            }

            var outputLines = new List<string>();
            foreach (var posRealm in characterPositionsList)
            {
                foreach (var pos in posRealm.Value)
                {
                    outputLines.Add($"{posRealm.Key},{pos.Value},{pos.Key}");
                }
            }
            File.WriteAllLines(path, outputLines, Encoding.UTF8);
            Log.Print(LogType.Debug, $"Characters order saved in '{path}'");
        }

        public void InvalidateLastSelectedCharacter()
        {
            var dir = GetAccountMetaDataDirectory();
            var path = Path.Combine(dir, LAST_CHARACTER_FILE);

            if (!File.Exists(path))
                return;

            File.WriteAllText(path, "");
            Log.Print(LogType.Debug, $"Invalidated last selected character entry in '{path}'");
        }

        public List<uint> GetAllCompletedQuests(string realmName, string charName)
        {
            var dir = GetAccountCharacterMetaDataDirectory(realmName, charName);
            var path = Path.Combine(dir, COMPLETED_QUESTS_FILE);

            if (!File.Exists(path))
                return new List<uint>();

            var completedQuestIds = new List<uint>();
            foreach (var line in File.ReadAllLines(path))
            {
                if (uint.TryParse(line.Split(',').FirstOrDefault(), out uint questId))
                    completedQuestIds.Add(questId);
            }
            return completedQuestIds;
        }

        public void MarkQuestAsCompleted(string realmName, string charName, uint questId)
        {
            var dir = GetAccountCharacterMetaDataDirectory(realmName, charName);
            var path = Path.Combine(dir, COMPLETED_QUESTS_FILE);

            var when = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            File.AppendAllLines(path, new[]{$"{questId},{when}"}, Encoding.UTF8);
        }

        public void MarkQuestAsNotCompleted(string realmName, string charName, uint questId)
        {
            var dir = GetAccountCharacterMetaDataDirectory(realmName, charName);
            var path = Path.Combine(dir, COMPLETED_QUESTS_FILE);

            if (!File.Exists(path))
                return;

            string needle = questId.ToString();
            List<string> lines = File.ReadAllLines(path).ToList();
            lines.RemoveAll(l => l.Split(',').FirstOrDefault()?.Equals(needle, StringComparison.Ordinal) ?? false);
            File.WriteAllLines(path, lines);
        }

        public void SaveCharacterSettingsStorage(string realmName, string charName, PlayerSettings.InternalStorage settings)
        {
            var dir = GetAccountCharacterMetaDataDirectory(realmName, charName);
            var path = Path.Combine(dir, SETTINGS_FILE);

            var options = new JsonSerializerOptions { WriteIndented = true };
            var jsonString = JsonSerializer.Serialize(settings, options);
            File.WriteAllText(path, jsonString, Encoding.UTF8);
        }

        public PlayerSettings.InternalStorage LoadCharacterSettingsStorage(string realmName, string charName)
        {
            var dir = GetAccountCharacterMetaDataDirectory(realmName, charName);
            var path = Path.Combine(dir, SETTINGS_FILE);

            if (!File.Exists(path))
            {
                var fallback = new PlayerSettings.InternalStorage();
                SaveCharacterSettingsStorage(realmName, charName, fallback);
                return fallback; // Default fallback
            }

            try
            {
                var jsonString = File.ReadAllText(path, Encoding.UTF8);
                var loadedJson = JsonSerializer.Deserialize<PlayerSettings.InternalStorage>(jsonString);
                return loadedJson ?? new PlayerSettings.InternalStorage();
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Warn, $"Failed to load character settings from '{path}': {ex.Message}");
                return new PlayerSettings.InternalStorage();
            }
        }
    }
    
    public class AccountData
    {
        public WowGuid128 Guid;
        public long Timestamp;
        public uint Type;
        public uint UncompressedSize;
        public byte[] CompressedData;
    }
    public class AccountDataManager
    {
        private const int MaxAccountDataFileSize = 16 * 1024 * 1024;

        public AccountData[] Data;
        string _accountName;
        string _realmName;

        public AccountDataManager(string accountName, string realmName)
        {
            _accountName = accountName;
            _realmName = (realmName ?? string.Empty).Trim();
        }

        public static bool IsGlobalDataType(uint type)
        {
            switch ((AccountDataType)type)
            {
                case AccountDataType.GlobalConfigCache:
                case AccountDataType.GlobalBindingsCache:
                case AccountDataType.GlobalMacrosCache:
                case AccountDataType.GlobalTTSCache:
                case AccountDataType.GlobalFlaggedCache:
                    return true;
            }
            return false;
        }

        public string GetAccountDataDirectory()
        {
            return AccountDataPathHelper.ResolveSafeDirectory(_accountName, _realmName);
        }

        public string GetFullFileName(WowGuid128 guid, uint type)
        {
            string file;
            if (IsGlobalDataType(type))
                file = $"data-{type}.bin";
            else
                file = $"data-{type}-{guid.GetLowValue()}-{guid.GetHighValue()}.bin";

            string path = GetAccountDataDirectory();
            path = Path.Combine(path, file);
            return path;
        }

        public void LoadAllData(WowGuid128 guid)
        {
            Data = new AccountData[ModernVersion.GetAccountDataCount()];

            for (uint i = 0; i < ModernVersion.GetAccountDataCount(); i++)
            {
                Data[i] = LoadData(guid, i);
            }
        }

        public AccountData LoadData(WowGuid128 guid, uint type)
        {
            string fileName = GetFullFileName(guid, type);
            if (!File.Exists(fileName))
                return null;

            try
            {
                using FileStream file = File.OpenRead(fileName);
                using BinaryReader reader = new BinaryReader(file);

                if (file.Length < 36)
                {
                    Log.Print(LogType.Warn, $"Corrupted account data file '{fileName}' (too short).");
                    return null;
                }

                var data = new AccountData();
                ulong guidLow = reader.ReadUInt64();
                ulong guidHigh = reader.ReadUInt64();
                data.Guid = new WowGuid128(guidHigh, guidLow);

                if (!IsGlobalDataType(type) && guid != data.Guid)
                {
                    Log.Print(LogType.Warn, $"Account data GUID mismatch in '{fileName}'.");
                    return null;
                }

                data.Timestamp = reader.ReadInt64();
                data.Type = reader.ReadUInt32();
                if (type != data.Type)
                {
                    Log.Print(LogType.Warn, $"Account data type mismatch in '{fileName}' (expected {type}, found {data.Type}).");
                    return null;
                }

                data.UncompressedSize = reader.ReadUInt32();

                int compressedSize = reader.ReadInt32();
                long remaining = file.Length - file.Position;
                if (compressedSize < 0 || compressedSize > remaining || compressedSize > MaxAccountDataFileSize)
                {
                    Log.Print(LogType.Warn, $"Invalid compressedSize {compressedSize} in '{fileName}' (remaining {remaining}).");
                    return null;
                }

                data.CompressedData = reader.ReadBytes(compressedSize);
                if (data.CompressedData.Length != compressedSize)
                    return null;

                return data;
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Warn, $"Failed to read account data file '{fileName}': {ex.Message}");
                return null;
            }
        }

        public void SaveData(WowGuid128 guid, long timestamp, uint type, uint uncompressedSize, byte[] compressedData)
        {
            if (compressedData == null || Data == null || type >= (uint)Data.Length)
                return;

            if (Data[type] == null)
                Data[type] = new();

            Data[type].Guid = guid;
            Data[type].Timestamp = timestamp;
            Data[type].Type = type;
            Data[type].UncompressedSize = uncompressedSize;
            Data[type].CompressedData = compressedData;

            using (BinaryWriter writer = new BinaryWriter(File.Open(GetFullFileName(guid, type), FileMode.Create)))
            {
                writer.Write(guid.GetLowValue());
                writer.Write(guid.GetHighValue());
                writer.Write(timestamp);
                writer.Write(type);
                writer.Write(uncompressedSize);
                writer.Write(compressedData.Length);
                writer.Write(compressedData);
            }
        }

        public byte[] LoadCUFProfiles()
        {
            string fileName = Path.Combine(GetAccountDataDirectory(), "cuf.bin");
            if (File.Exists(fileName))
                return File.ReadAllBytes(fileName);

            return new byte[4];
        }

        public void SaveCUFProfiles(byte[] data)
        {
            if (data == null)
                return;

            string fileName = Path.Combine(GetAccountDataDirectory(), "cuf.bin");

            using (BinaryWriter writer = new BinaryWriter(File.Open(fileName, FileMode.Create)))
            {
                writer.Write(data);
            }
        }
    }
}
