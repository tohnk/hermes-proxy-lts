// Copyright (c) CypherCore <http://github.com/CypherCore> All rights reserved.
// Licensed under the GNU GENERAL PUBLIC LICENSE. See LICENSE file in the project root for full license information.

using Framework.Constants;
using Framework.Logging;
using Framework.Networking;
using Framework.Web;
using System;
using System.IO;
using System.Net;
using System.Reflection;

namespace BNetServer
{
    public class LoginServiceManager : Singleton<LoginServiceManager>
    {
        FormInputs formInputs;
        IPEndPoint externalAddress;
        IPEndPoint localAddress;

        LoginServiceManager() 
        {
            formInputs = new FormInputs();
        }

        public void Initialize()
        {
            int port = Framework.Settings.RestPort;
            if (port <= 0 || port > 0xFFFF)
            {
                Log.Print(LogType.Error, $"Specified login service port ({port}) out of allowed range (1-65535), defaulting to 8081");
                port = 8081;
            }

            localAddress = new IPEndPoint(IPAddress.Loopback, port);

            string configuredAddress = Framework.Settings.ExternalAddress;
            try
            {
                IPAddress resolved = NetworkUtils.ResolveOrDirectIPv64(configuredAddress);
                externalAddress = new IPEndPoint(resolved, port);
            }
            catch (Exception ex)
            {
                Log.Print(LogType.Error, $"Could not resolve LoginREST.ExternalAddress '{configuredAddress}': {ex.Message}; falling back to loopback.");
                externalAddress = localAddress;
            }

            // set up form inputs 
            formInputs.Inputs.Clear();
            formInputs.Type = "LOGIN_FORM";

            var input = new FormInput();
            input.Id = "account_name";
            input.Type = "text";
            input.Label = "E-mail";
            input.MaxLength = 320;
            formInputs.Inputs.Add(input);

            input = new FormInput();
            input.Id = "password";
            input.Type = "password";
            input.Label = "Password";
            input.MaxLength = 16;
            formInputs.Inputs.Add(input);

            input = new FormInput();
            input.Id = "log_in_submit";
            input.Type = "submit";
            input.Label = "Log In";
            formInputs.Inputs.Add(input);
        }

        public IPEndPoint GetAddressForClient(IPAddress address)
        {
            if (address != null && IPAddress.IsLoopback(address))
                return localAddress;

            return externalAddress ?? localAddress;
        }

        public FormInputs GetFormInput()
        {
            return formInputs;
        }
    }

    public enum ServiceRequirement
    {
        Unauthorized,
        LoggedIn,
        Always,
    }

    [AttributeUsage(AttributeTargets.Method)]
    public sealed class ServiceAttribute : Attribute
    {
        public ServiceRequirement Requirement { get; set; }
        public OriginalHash ServiceHash { get; set; }
        public uint MethodId { get; set; }

        public ServiceAttribute(ServiceRequirement requirement, OriginalHash serviceHash, uint methodId)
        {
            Requirement = requirement;
            ServiceHash = serviceHash;
            MethodId = methodId;
        }
    }
}
