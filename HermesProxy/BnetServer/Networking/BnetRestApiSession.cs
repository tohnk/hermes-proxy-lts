// Copyright (c) CypherCore <http://github.com/CypherCore> All rights reserved.
// Licensed under the GNU GENERAL PUBLIC LICENSE. See LICENSE file in the project root for full license information.

using Framework.Constants;
using Framework.Networking;
using Framework.Serialization;
using Framework.Web;
using System;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using HermesProxy.Auth;
using HermesProxy.Enums;
using HermesProxy.World.Server;

namespace BNetServer.Networking
{
    public class BnetRestApiSession : SSLSocket
    {
        private const string BNET_SERVER_BASE_PATH = "/bnetserver/";
        private const string TICKET_PREFIX = "HP-"; // Hermes Proxy

        public BnetRestApiSession(Socket socket) : base(socket) { }

        public override void Accept()
        {
            // Setup SSL connection
            AsyncHandshake(BnetServerCertificate.Certificate);
        }

        public override async Task ReadHandler(byte[] data, int receivedLength)
        {
            var httpRequest = HttpHelper.ParseRequest(data, receivedLength);
            if (httpRequest == null || !await RequestRouter(httpRequest))
            {
                CloseSocket();
                return;
            }

            await AsyncRead(); // Read next request
        }

        public async Task<bool> RequestRouter(HttpHeader httpRequest)
        {
            if (string.IsNullOrEmpty(httpRequest.Path) || !httpRequest.Path.StartsWith(BNET_SERVER_BASE_PATH, StringComparison.Ordinal))
            {
                await SendEmptyResponse(HttpCode.NotFound);
                return false;
            }

            string path = httpRequest.Path.Substring(BNET_SERVER_BASE_PATH.Length);
            string[] pathElements = path.Split('/');

            switch (pathElements[0], httpRequest.Method)
            {
                case ("login", "GET"):
                    await SendResponse(HttpCode.Ok, LoginServiceManager.Instance.GetFormInput());
                    return true;
                case ("login", "POST"):
                    await HandleLoginRequest(pathElements, httpRequest);
                    return true;
                default:
                    await SendEmptyResponse(HttpCode.NotFound);
                    return false;
            }
        }

        public Task HandleLoginRequest(string[] pathElements, HttpHeader request)
        {
            if (pathElements == null || pathElements.Length < 4)
                return SendEmptyResponse(HttpCode.BadRequest);

            string platform = pathElements[1];
            if (platform != "Win" && platform != "Wn64" && platform != "Mc64" && platform != "MacA")
                return SendEmptyResponse(HttpCode.BadRequest);

            if (!uint.TryParse(pathElements[2], out uint build))
                return SendEmptyResponse(HttpCode.BadRequest);

            string locale = pathElements[3];
            if (!LocaleChecker.IsValidLocale(locale))
                return SendEmptyResponse(HttpCode.BadRequest);

            LogonData loginForm = Json.CreateObject<LogonData>(request.Content);
            if (loginForm == null || loginForm.Inputs == null)
                return SendEmptyResponse(HttpCode.BadRequest);

            HermesProxy.GlobalSessionData globalSession = new();

            // Format: "login/$platform/$build/$locale/"
            globalSession.OS = platform;
            globalSession.Build = build;
            globalSession.Locale = locale;

            // Should never happen. Session.HandleLogon checks version already
            if (Framework.Settings.ClientBuild != (ClientVersionBuild) globalSession.Build)
                return SendAuthError(AuthResult.FAIL_WRONG_MODERN_VER);

            string login = "";
            string password = "";

            foreach (var field in loginForm.Inputs)
            {
                if (field == null || field.Value == null)
                    continue;

                switch (field.Id)
                {
                    case "account_name": login = field.Value.Trim().ToUpperInvariant(); break;
                    case "password": password = field.Value; break;
                }
            }

            if (string.IsNullOrEmpty(login) || login.Length > 255)
                return SendAuthError(AuthResult.FAIL_UNKNOWN_ACCOUNT);

            globalSession.AuthClient = new(globalSession);
            AuthResult response = globalSession.AuthClient.ConnectToAuthServer(login, password, globalSession.Locale);
            if (response != AuthResult.SUCCESS)
            { // Error handling
                return SendAuthError(response);
            }
            else
            {
                // Request realmlist now, we probably need it later anyways
                globalSession.AuthClient.SendRealmListUpdateRequest();

                // Ticket creation
                LogonResult loginResult = new();
                byte[] ticket = Array.Empty<byte>().GenerateRandomKey(20);
                string loginTicket = TICKET_PREFIX + ticket.ToHexString();

                globalSession.LoginTicket = loginTicket;
                globalSession.LoginTicketExpiry = Time.UnixTime + 10000;
                globalSession.Username = login;
                globalSession.AccountMetaDataMgr = new AccountMetaDataManager(login);
                BnetSessionTicketStorage.AddNewSessionByName(login, globalSession);
                BnetSessionTicketStorage.AddNewSessionByTicket(loginTicket, globalSession);

                loginResult.LoginTicket = loginTicket;
                loginResult.AuthenticationState = "DONE";
                return SendResponse(HttpCode.Ok, loginResult);
            }
        }

        async Task SendResponse<T>(HttpCode code, T response)
        {
            await AsyncWrite(HttpHelper.CreateResponse(code, Json.CreateString(response)));
        }

        async Task SendAuthError(AuthResult response)
        {
            LogonResult loginResult = new();
            (loginResult.AuthenticationState, loginResult.ErrorCode, loginResult.ErrorMessage) = response switch
            {
                AuthResult.FAIL_UNKNOWN_ACCOUNT    => ("LOGIN", "UNABLE_TO_DECODE", "Invalid username or password."),
                AuthResult.FAIL_INCORRECT_PASSWORD => ("LOGIN", "UNABLE_TO_DECODE", "Invalid password."),
                AuthResult.FAIL_BANNED             => ("LOGIN", "UNABLE_TO_DECODE", "This account has been closed and is no longer available for use."),
                AuthResult.FAIL_SUSPENDED          => ("LOGIN", "UNABLE_TO_DECODE", "This account has been temporarily suspended."),
                AuthResult.FAIL_VERSION_INVALID    => ("LOGIN", "UNABLE_TO_DECODE", "Your version is not supported by this server.\nMake sure you are using the latest HermesProxy version from GitHub.\n(Maybe HermesProxy is blocked on the server)\n"),

                AuthResult.FAIL_INTERNAL_ERROR     => ("LOGON", "UNABLE_TO_DECODE", "There was an internal error. Please try again later."),
                _ => ("LOGON", "UNABLE_TO_DECODE", $"Error: {response}"),
            };

            await SendResponse(HttpCode.BadRequest, loginResult);
        }

        async Task SendEmptyResponse(HttpCode code)
        {
            await AsyncWrite(HttpHelper.CreateResponse(code, "{}", closeConnection: true));
        }
    }
}
