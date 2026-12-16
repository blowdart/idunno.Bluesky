// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net.Http.Headers;
using System.Text;

namespace idunno.AtProto;

internal static class InternalHttpRequestResponseExtensions
{
    private const string DPoPNonceHeaderName = "DPoP-Nonce";

    /// <summary>
    /// Checks if the <paramref name="httpResponseHeaders"/> contains a DPoP nonce header.
    /// </summary>
    /// <param name="httpResponseHeaders">The <see cref="HttpRequestHeaders"/> to look through.</param>
    /// <returns><see langword="true"/> if the <paramref name="httpResponseHeaders"/> contains a DPoP nonce header, otherwise <see langword="false"/>.</returns>
    public static bool ContainsDPoPNonce(this HttpResponseHeaders httpResponseHeaders)
    {
        return httpResponseHeaders.Contains(DPoPNonceHeaderName);
    }

    /// <summary>
    /// Returns the DPoP nonce header from the <paramref name="httpResponseHeaders"/> if present, otherwise returns null.
    /// </summary>
    /// <param name="httpResponseHeaders">The <see cref="HttpRequestHeaders"/> to look through.</param>
    /// <returns>The DPoP nonce header from the <paramref name="httpResponseHeaders"/> if present, otherwise null</returns>
    public static string? DPoPNonce(this HttpResponseHeaders httpResponseHeaders)
    {
        if (httpResponseHeaders.TryGetValues(DPoPNonceHeaderName, out IEnumerable<string>? values))
        {
            return values.FirstOrDefault();
        }
        else
        {
            return null;
        }
    }

    /// <summary>
    /// Checks whether the <paramref name="httpResponseHeaders"/> contain a <c>DPoP</c> <c>WWW-Authenticate</c> challenge whose
    /// error code auth-param is exactly <paramref name="error"/>.
    /// </summary>
    /// <param name="httpResponseHeaders">The <see cref="HttpResponseHeaders"/> to look through.</param>
    /// <param name="error">The OAuth error code to match, compared ordinally.</param>
    /// <returns><see langword="true"/> if a matching challenge is present, otherwise <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>The auth-params are parsed rather than prefix matched, so the error code may appear in any position.</para>
    /// </remarks>
    public static bool HasDPoPChallengeError(this HttpResponseHeaders httpResponseHeaders, string error)
    {
        return httpResponseHeaders.WwwAuthenticate.Any(challenge =>
            string.Equals(challenge.Scheme, "DPoP", StringComparison.OrdinalIgnoreCase) &&
            challenge.Parameter is not null &&
            string.Equals(GetAuthParameter(challenge.Parameter, "error"), error, StringComparison.Ordinal));
    }

    /// <summary>
    /// Returns the value of the named auth-param from a challenge's comma-separated parameter list, unquoting quoted-string values.
    /// </summary>
    /// <param name="parameters">The challenge's auth-param list.</param>
    /// <param name="name">The parameter name to find, compared case-insensitively.</param>
    /// <returns>The first value of the named parameter, or <see langword="null"/> if it is absent or the list is malformed before it.</returns>
    private static string? GetAuthParameter(string parameters, string name)
    {
        int position = 0;

        while (position < parameters.Length)
        {
            while (position < parameters.Length && (parameters[position] == ',' || char.IsWhiteSpace(parameters[position])))
            {
                position++;
            }

            int equals = parameters.IndexOf('=', position);
            if (equals < 0)
            {
                return null;
            }

            string parameterName = parameters[position..equals].Trim();
            position = equals + 1;

            while (position < parameters.Length && char.IsWhiteSpace(parameters[position]))
            {
                position++;
            }

            StringBuilder value = new();
            if (position < parameters.Length && parameters[position] == '"')
            {
                position++;
                bool closed = false;
                while (position < parameters.Length)
                {
                    char current = parameters[position++];
                    if (current == '\\' && position < parameters.Length)
                    {
                        value.Append(parameters[position++]);
                    }
                    else if (current == '"')
                    {
                        closed = true;
                        break;
                    }
                    else
                    {
                        value.Append(current);
                    }
                }

                if (!closed)
                {
                    return null;
                }
            }
            else
            {
                int end = parameters.IndexOf(',', position);
                if (end < 0)
                {
                    end = parameters.Length;
                }

                value.Append(parameters.AsSpan(position, end - position).Trim());
                position = end;
            }

            if (string.Equals(parameterName, name, StringComparison.OrdinalIgnoreCase))
            {
                return value.ToString();
            }
        }

        return null;
    }
}