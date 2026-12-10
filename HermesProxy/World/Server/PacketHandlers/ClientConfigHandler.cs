using BNetServer.Services;
using Framework.Constants;
using Framework.Logging;
using HermesProxy.Enums;
using HermesProxy.World;
using HermesProxy.World.Enums;
using HermesProxy.World.Objects;
using HermesProxy.World.Server.Packets;

namespace HermesProxy.World.Server
{
    public partial class WorldSocket
    {
        // Handlers for CMSG opcodes coming from the modern client
        [PacketHandler(Opcode.CMSG_UPDATE_ACCOUNT_DATA)]
        void HandleUpdateAccountData(UserClientUpdateAccountData data)
        {
            var mgr = GetSession()?.AccountDataMgr;
            if (mgr == null || mgr.Data == null || data.DataType >= (uint)mgr.Data.Length)
                return;

            mgr.SaveData(data.PlayerGuid, data.Time, data.DataType, data.Size, data.CompressedData);
        }

        [PacketHandler(Opcode.CMSG_REQUEST_ACCOUNT_DATA)]
        void HandleRequestAccountData(RequestAccountData data)
        {
            var mgr = GetSession()?.AccountDataMgr;
            if (mgr == null || mgr.Data == null || data.DataType >= (uint)mgr.Data.Length)
                return;

            if (mgr.Data[data.DataType] == null)
            {
                Log.Print(LogType.Error, $"Client requested missing account data {data.DataType}.");
                mgr.Data[data.DataType] = new();
                mgr.Data[data.DataType].Type = data.DataType;
                mgr.Data[data.DataType].Timestamp = Time.UnixTime;
                mgr.Data[data.DataType].UncompressedSize = 0;
                mgr.Data[data.DataType].CompressedData = System.Array.Empty<byte>();
            }

            mgr.Data[data.DataType].Guid = data.PlayerGuid;
            UpdateAccountData update = new(mgr.Data[data.DataType]);
            SendPacket(update);
        }

        [PacketHandler(Opcode.CMSG_SAVE_CUF_PROFILES)]
        void HandleUpdateAccountData(SaveCUFProfiles cuf)
        {
            var mgr = GetSession()?.AccountDataMgr;
            if (mgr == null)
                return;

            mgr.SaveCUFProfiles(cuf.Data);
        }
    }
}
