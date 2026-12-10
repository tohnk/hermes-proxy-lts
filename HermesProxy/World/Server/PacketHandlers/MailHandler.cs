using Framework.Constants;
using HermesProxy.Enums;
using HermesProxy.World;
using HermesProxy.World.Enums;
using HermesProxy.World.Objects;
using HermesProxy.World.Server.Packets;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using static HermesProxy.World.Server.Packets.SendMail;

namespace HermesProxy.World.Server
{
    public partial class WorldSocket
    {
        public const int MaxMailAttachments = 12;

        private readonly object _mailSendQueueLock = new();
        private Task _mailSendQueueTask = Task.CompletedTask;

        // Handlers for CMSG opcodes coming from the modern client
        [PacketHandler(Opcode.CMSG_QUERY_NEXT_MAIL_TIME)]
        void HandleMailGetList(EmptyClientPacket mail)
        {
            WorldPacket packet = new WorldPacket(Opcode.MSG_QUERY_NEXT_MAIL_TIME);
            SendPacketToServer(packet);
        }

        [PacketHandler(Opcode.CMSG_MAIL_GET_LIST)]
        void HandleMailGetList(MailGetList mail)
        {
            WorldPacket packet = new WorldPacket(Opcode.CMSG_MAIL_GET_LIST);
            packet.WriteGuid(mail.Mailbox.To64());
            SendPacketToServer(packet);
        }

        [PacketHandler(Opcode.CMSG_MAIL_CREATE_TEXT_ITEM)]
        void HandleMailCreateTextItem(MailCreateTextItem mail)
        {
            WorldPacket packet = new WorldPacket(Opcode.CMSG_MAIL_CREATE_TEXT_ITEM);
            packet.WriteGuid(mail.Mailbox.To64());
            packet.WriteUInt32(mail.MailID);
            if (LegacyVersion.RemovedInVersion(ClientVersionBuild.V3_0_2_9056))
                packet.WriteUInt32(0); // Mail Template Id
            SendPacketToServer(packet);
        }

        [PacketHandler(Opcode.CMSG_MAIL_DELETE)]
        void HandleMailDelete(MailDelete mail)
        {
            var goGuid = GetSession().GameState.CurrentInteractedWithGO;
            if (goGuid == null)
                return;

            WorldPacket packet = new WorldPacket(Opcode.CMSG_MAIL_DELETE);
            packet.WriteGuid(goGuid.To64());
            packet.WriteUInt32(mail.MailID);
            if (LegacyVersion.AddedInVersion(ClientVersionBuild.V2_0_1_6180))
                packet.WriteUInt32(0); // Mail Template Id
            SendPacketToServer(packet);
        }

        [PacketHandler(Opcode.CMSG_MAIL_MARK_AS_READ)]
        void HandleMailMarkAsRead(MailMarkAsRead mail)
        {
            WorldPacket packet = new WorldPacket(Opcode.CMSG_MAIL_MARK_AS_READ);
            packet.WriteGuid(mail.Mailbox.To64());
            packet.WriteUInt32(mail.MailID);
            SendPacketToServer(packet);
        }

        [PacketHandler(Opcode.CMSG_MAIL_RETURN_TO_SENDER)]
        void HandleMailReturnToSender(MailReturnToSender mail)
        {
            var goGuid = GetSession().GameState.CurrentInteractedWithGO;
            if (goGuid == null)
                return;

            WorldPacket packet = new WorldPacket(Opcode.CMSG_MAIL_RETURN_TO_SENDER);
            packet.WriteGuid(goGuid.To64());
            packet.WriteUInt32(mail.MailID);
            if (LegacyVersion.AddedInVersion(ClientVersionBuild.V2_0_1_6180))
                packet.WriteGuid(mail.SenderGUID.To64());
            SendPacketToServer(packet);
        }

        [PacketHandler(Opcode.CMSG_MAIL_TAKE_ITEM)]
        void HandleMailTakeItem(MailTakeItem mail)
        {
            WorldPacket packet = new WorldPacket(Opcode.CMSG_MAIL_TAKE_ITEM);
            packet.WriteGuid(mail.Mailbox.To64());
            packet.WriteUInt32(mail.MailID);
            if (LegacyVersion.AddedInVersion(ClientVersionBuild.V2_0_1_6180))
                packet.WriteUInt32(mail.AttachID);
            SendPacketToServer(packet);
        }

        [PacketHandler(Opcode.CMSG_MAIL_TAKE_MONEY)]
        void HandleMailTakeMoney(MailTakeMoney mail)
        {
            WorldPacket packet = new WorldPacket(Opcode.CMSG_MAIL_TAKE_MONEY);
            packet.WriteGuid(mail.Mailbox.To64());
            packet.WriteUInt32(mail.MailID);
            SendPacketToServer(packet);
        }

        static WorldPacket BuildSendMailPacket(SendMail mail, List<MailAttachment> attachments, uint sendMoney, uint cod)
        {
            WorldPacket packet = new WorldPacket(Opcode.CMSG_SEND_MAIL);
            packet.WriteGuid(mail.Mailbox.To64());
            packet.WriteCString(mail.Target);
            packet.WriteCString(mail.Subject);
            packet.WriteCString(mail.Body);
            packet.WriteInt32(mail.StationeryID);
            packet.WriteUInt32(0); // unk

            if (LegacyVersion.AddedInVersion(ClientVersionBuild.V2_0_1_6180))
            {
                packet.WriteUInt8((byte)attachments.Count);
                foreach (var item in attachments)
                {
                    packet.WriteUInt8(item.AttachPosition);
                    packet.WriteGuid(item.ItemGUID.To64());
                }
            }
            else
            {
                if (attachments.Count > 0)
                    packet.WriteGuid(attachments[0].ItemGUID.To64());
                else
                    packet.WriteGuid(WowGuid64.Empty);
            }

            packet.WriteUInt32(sendMoney);
            packet.WriteUInt32(cod);
            packet.WriteUInt64(0); // unk
            packet.WriteUInt8(0); // unk
            return packet;
        }

        public static List<(uint SendMoney, uint Cod, List<MailAttachment> Attachments)> PlanMailSplits(
            long sendMoney,
            long cod,
            List<MailAttachment> attachments,
            bool supportsMultiAttachments,
            out string errorMessage)
        {
            errorMessage = null;
            if (sendMoney < 0 || sendMoney > uint.MaxValue || cod < 0 || cod > uint.MaxValue)
            {
                errorMessage = "Mail money or C.O.D. amount is out of range for legacy servers.";
                return null;
            }

            if (attachments.Count > MaxMailAttachments)
            {
                errorMessage = $"Cannot send more than {MaxMailAttachments} mail attachments.";
                return null;
            }

            if (supportsMultiAttachments || attachments.Count <= 1)
            {
                return new List<(uint, uint, List<MailAttachment>)>
                {
                    ((uint)sendMoney, (uint)cod, attachments)
                };
            }

            // Vanilla servers only support 1 item per mail; splitting a COD would alter or drop the price.
            if (cod > 0)
            {
                errorMessage = "Vanilla servers do not support C.O.D. with multiple attachments. Please send one item at a time.";
                return null;
            }

            var splits = new List<(uint, uint, List<MailAttachment>)>(attachments.Count);
            for (int i = 0; i < attachments.Count; i++)
            {
                uint moneyForThisMail = i == 0 ? (uint)sendMoney : 0u;
                splits.Add((moneyForThisMail, 0u, new List<MailAttachment> { attachments[i] }));
            }
            return splits;
        }

        void EnqueueDelayedMailPackets(List<WorldPacket> remainingPackets)
        {
            lock (_mailSendQueueLock)
            {
                _mailSendQueueTask = _mailSendQueueTask.ContinueWith(
                    async _ =>
                    {
                        foreach (var packet in remainingPackets)
                        {
                            await Task.Delay(500).ConfigureAwait(false);
                            if (!IsOpen())
                                return;

                            var session = GetSession();
                            if (session?.WorldClient == null)
                                return;

                            SendPacketToServer(packet);
                        }
                    },
                    CancellationToken.None,
                    TaskContinuationOptions.None,
                    TaskScheduler.Default).Unwrap();
            }
        }

        [PacketHandler(Opcode.CMSG_SEND_MAIL)]
        void HandleSendMail(SendMail mail)
        {
            bool supportsMultiAttachments = LegacyVersion.AddedInVersion(ClientVersionBuild.V2_0_1_6180);
            var splits = PlanMailSplits(mail.SendMoney, mail.Cod, mail.Attachments, supportsMultiAttachments, out string errorMessage);
            if (splits == null)
            {
                if (!string.IsNullOrEmpty(errorMessage))
                    GetSession().SendHermesTextMessage(errorMessage, isError: true);
                return;
            }

            SendPacketToServer(BuildSendMailPacket(mail, splits[0].Attachments, splits[0].SendMoney, splits[0].Cod));
            if (splits.Count > 1)
            {
                var remainingPackets = new List<WorldPacket>(splits.Count - 1);
                for (int i = 1; i < splits.Count; i++)
                    remainingPackets.Add(BuildSendMailPacket(mail, splits[i].Attachments, splits[i].SendMoney, splits[i].Cod));

                EnqueueDelayedMailPackets(remainingPackets);
            }
        }
    }
}
