using System;
using System.Collections.Generic;
using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Server.Implementations.Security
{
    public partial class AuthorizationContext
    {
        /// <summary>
        /// Gets the auth.
        /// </summary>
        /// <param name="httpReq">The HTTP request.</param>
        /// <returns>Dictionary{System.StringSystem.String}.</returns>
        private Dictionary<string, string>? GetAuthorizationDictionary(HttpRequest httpReq)
        {
            var auth = httpReq.Headers[HeaderNames.Authorization];

            if (_configurationManager.Configuration.EnableLegacyAuthorization && string.IsNullOrEmpty(auth))
            {
                auth = httpReq.Headers["X-Emby-Authorization"];
            }

            return auth.Count > 0 ? GetAuthorization(auth[0]) : null;
        }

        /// <summary>
        /// Gets the authorization.
        /// </summary>
        /// <param name="authorizationHeader">The authorization header.</param>
        /// <returns>Dictionary{System.StringSystem.String}.</returns>
        private Dictionary<string, string>? GetAuthorization(ReadOnlySpan<char> authorizationHeader)
        {
            var firstSpace = authorizationHeader.IndexOf(' ');

            // There should be at least two parts
            if (firstSpace == -1)
            {
                return null;
            }

            var name = authorizationHeader[..firstSpace];

            var validName = name.Equals("MediaBrowser", StringComparison.OrdinalIgnoreCase);
            validName = validName || (_configurationManager.Configuration.EnableLegacyAuthorization && name.Equals("Emby", StringComparison.OrdinalIgnoreCase));

            if (!validName)
            {
                return null;
            }

            // Remove up until the first space
            authorizationHeader = authorizationHeader[(firstSpace + 1)..];
            return GetParts(authorizationHeader);
        }

        /// <summary>
        /// Get the authorization header components.
        /// </summary>
        /// <param name="authorizationHeader">The authorization header.</param>
        /// <returns>Dictionary{System.StringSystem.String}.</returns>
        public static Dictionary<string, string> GetParts(ReadOnlySpan<char> authorizationHeader)
        {
            var result = new Dictionary<string, string>();
            var escaped = false;
            int start = 0;
            string key = string.Empty;

            int i;
            for (i = 0; i < authorizationHeader.Length; i++)
            {
                var step = ParseHeaderCharacter(authorizationHeader, i, result, new HeaderParseState(escaped, start, key));
                escaped = step.Escaped;
                start = step.Start;
                key = step.Key;
            }

            // Add last value
            if (start < i)
            {
                result[key] = WebUtility.UrlDecode(authorizationHeader[start..i].Trim('"').ToString());
            }

            return result;
        }

        private static HeaderParseState ParseHeaderCharacter(ReadOnlySpan<char> authorizationHeader, int i, Dictionary<string, string> result, HeaderParseState current)
        {
            var escaped = current.Escaped;
            var start = current.Start;
            var key = current.Key;
            var token = authorizationHeader[i];
            if (token == '"' || token == ',')
            {
                // Applying a XOR logic to evaluate whether it is opening or closing a value
                escaped = (!escaped) == (token == '"');
                if (token == ',' && !escaped)
                {
                    // Meeting a comma after a closing escape char means the value is complete
                    if (start < i)
                    {
                        result[key] = WebUtility.UrlDecode(authorizationHeader[start..i].Trim('"').ToString());
                        key = string.Empty;
                    }

                    start = i + 1;
                }
            }
            else if (!escaped && token == '=')
            {
                key = authorizationHeader[start..i].Trim().ToString();
                start = i + 1;
            }

            return new HeaderParseState(escaped, start, key);
        }

        private readonly record struct HeaderParseState(bool Escaped, int Start, string Key);
    }
}
