using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace ChartAnalysis.Services;

/// <summary>
/// Cached HTTP validators and content hash for one conditional-request resource.
/// </summary>
public sealed record ConditionalHttpEntry(
    string? ETag,
    DateTimeOffset? LastModified,
    DateTimeOffset LastCheckedUtc,
    string? ContentHash);

/// <summary>
/// In-memory store of <see cref="ConditionalHttpEntry"/> values keyed by request URL
/// (ordinal comparison), plus helpers for conditional GET headers, 304 detection,
/// entry creation/touch and content hashing.
/// </summary>
public sealed class ConditionalHttpCache
{
    private readonly ConcurrentDictionary<string, ConditionalHttpEntry> _entries =
        new(StringComparer.Ordinal);

    /// <summary>Number of cached entries.</summary>
    public int Count => _entries.Count;

    /// <summary>Looks up the cached entry for <paramref name="key"/>.</summary>
    public bool TryGet(string key, out ConditionalHttpEntry entry) =>
        _entries.TryGetValue(key, out entry!);

    /// <summary>Stores <paramref name="entry"/> for <paramref name="key"/>, replacing any existing value.</summary>
    public void Set(string key, ConditionalHttpEntry entry) =>
        _entries[key] = entry;

    /// <summary>Removes the cached entry for <paramref name="key"/>, if any.</summary>
    public void Remove(string key) =>
        _entries.TryRemove(key, out _);

    /// <summary>Removes every cached entry.</summary>
    public void Clear() =>
        _entries.Clear();

    /// <summary>
    /// Adds <c>If-None-Match</c> (when an ETag is present) and <c>If-Modified-Since</c>
    /// (from <see cref="ConditionalHttpEntry.LastModified"/>, otherwise from
    /// <see cref="ConditionalHttpEntry.LastCheckedUtc"/> truncated to whole seconds) to
    /// <paramref name="request"/>. Does nothing for a forced refresh, a null entry, or
    /// headers that are already present.
    /// </summary>
    public static void ApplyHeaders(
        HttpRequestMessage request,
        ConditionalHttpEntry? entry,
        bool forceRefresh = false)
    {
        if (forceRefresh || entry is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(entry.ETag) && !request.Headers.Contains("If-None-Match"))
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", entry.ETag!.Trim());
        }

        if (!request.Headers.Contains("If-Modified-Since"))
        {
            var since = entry.LastModified ?? TruncateToSeconds(entry.LastCheckedUtc);
            request.Headers.TryAddWithoutValidation("If-Modified-Since", since.ToUniversalTime().ToString("R"));
        }
    }

    /// <summary>True when <paramref name="response"/> is HTTP 304 Not Modified.</summary>
    public static bool IsNotModified(HttpResponseMessage response) =>
        response.StatusCode == HttpStatusCode.NotModified;

    /// <summary>
    /// Builds an entry from a successful response: copies the ETag and content
    /// Last-Modified header when present, and records the check time and content hash.
    /// </summary>
    public static ConditionalHttpEntry CreateEntry(
        HttpResponseMessage response,
        string? contentHash,
        DateTimeOffset checkedAtUtc) =>
        new(
            response.Headers.ETag?.ToString(),
            response.Content?.Headers.LastModified,
            checkedAtUtc,
            contentHash);

    /// <summary>
    /// Returns a copy of <paramref name="entry"/> with the same validators and hash
    /// but an updated <see cref="ConditionalHttpEntry.LastCheckedUtc"/>.
    /// </summary>
    public static ConditionalHttpEntry Touch(ConditionalHttpEntry entry, DateTimeOffset checkedAtUtc) =>
        entry with { LastCheckedUtc = checkedAtUtc };

    /// <summary>Returns the SHA-256 hash of <paramref name="content"/> as lowercase hex.</summary>
    public static string HashContent(byte[] content) =>
        Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();

    private static DateTimeOffset TruncateToSeconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return new DateTimeOffset(utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond), TimeSpan.Zero);
    }
}
