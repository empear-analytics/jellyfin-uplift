#pragma warning disable CS1591

using System;
using System.Collections.Generic;

namespace MediaBrowser.Model.Cryptography
{
    public partial class PasswordHash
    {
        public static PasswordHash Parse(ReadOnlySpan<char> hashString)
        {
            if (hashString.IsEmpty)
            {
                throw new ArgumentException("String can't be empty", nameof(hashString));
            }

            if (hashString[0] != '$')
            {
                throw new FormatException("Hash string must start with a $");
            }

            // Ignore first $
            hashString = hashString[1..];

            int nextSegment = hashString.IndexOf('$');
            if (IsMissingId(hashString, nextSegment))
            {
                throw new FormatException("Hash string must contain a valid id");
            }

            if (nextSegment == -1)
            {
                return new PasswordHash(hashString.ToString(), Array.Empty<byte>());
            }

            ReadOnlySpan<char> id = hashString[..nextSegment];
            hashString = hashString[(nextSegment + 1)..];
            Dictionary<string, string>? parameters = null;

            nextSegment = hashString.IndexOf('$');

            // Optional parameters
            ReadOnlySpan<char> parametersSpan = nextSegment == -1 ? hashString : hashString[..nextSegment];
            if (parametersSpan.Contains('='))
            {
                parameters = ParseParameters(parametersSpan);

                if (nextSegment == -1)
                {
                    // parameters can't be null here
                    return new PasswordHash(id.ToString(), Array.Empty<byte>(), Array.Empty<byte>(), parameters!);
                }

                hashString = hashString[(nextSegment + 1)..];
                nextSegment = hashString.IndexOf('$');
            }

            return ParseSaltAndHash(id, hashString, nextSegment, parameters);
        }

        private static bool IsMissingId(ReadOnlySpan<char> hashString, int nextSegment)
        {
            return hashString.IsEmpty || nextSegment == 0;
        }

        private static Dictionary<string, string>? ParseParameters(ReadOnlySpan<char> parametersSpan)
        {
            Dictionary<string, string>? parameters = null;
            while (!parametersSpan.IsEmpty)
            {
                ReadOnlySpan<char> parameter;
                int index = parametersSpan.IndexOf(',');
                if (index == -1)
                {
                    parameter = parametersSpan;
                    parametersSpan = ReadOnlySpan<char>.Empty;
                }
                else
                {
                    parameter = parametersSpan[..index];
                    parametersSpan = parametersSpan[(index + 1)..];
                }

                int splitIndex = parameter.IndexOf('=');
                if (IsMalformedParameterSplit(splitIndex, parameter))
                {
                    throw new FormatException("Malformed parameter in password hash string");
                }

                (parameters ??= new Dictionary<string, string>()).Add(
                    parameter[..splitIndex].ToString(),
                    parameter[(splitIndex + 1)..].ToString());
            }

            return parameters;
        }

        private static bool IsMalformedParameterSplit(int splitIndex, ReadOnlySpan<char> parameter)
        {
            return splitIndex == -1 || splitIndex == 0 || splitIndex == parameter.Length - 1;
        }

        private static PasswordHash ParseSaltAndHash(ReadOnlySpan<char> id, ReadOnlySpan<char> hashString, int nextSegment, Dictionary<string, string>? parameters)
        {
            if (nextSegment == 0)
            {
                throw new FormatException("Hash string contains an empty segment");
            }

            byte[] hash;
            byte[] salt;

            if (nextSegment == -1)
            {
                salt = Array.Empty<byte>();
                hash = Convert.FromHexString(hashString);
            }
            else
            {
                salt = Convert.FromHexString(hashString[..nextSegment]);
                hashString = hashString[(nextSegment + 1)..];
                nextSegment = hashString.IndexOf('$');
                if (nextSegment != -1)
                {
                    throw new FormatException("Hash string contains too many segments");
                }

                if (hashString.IsEmpty)
                {
                    throw new FormatException("Hash segment is empty");
                }

                hash = Convert.FromHexString(hashString);
            }

            return new PasswordHash(id.ToString(), hash, salt, parameters ?? new Dictionary<string, string>());
        }
    }
}
