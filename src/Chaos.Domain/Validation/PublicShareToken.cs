using System.Security.Cryptography;

namespace Chaos.Domain.Validation;

/// <summary>The secret part of a public link: 128 random bits, so the link cannot be guessed.</summary>
public static class PublicShareToken
{
    public static string New() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
