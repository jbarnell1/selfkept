namespace SelfKept.Core.DTOs;

/// <summary>
/// An article in a reference library the owner runs on their own network, such as WikiMed served
/// by kiwix-serve (docs/wikimed-design.md). Source names the library ("WikiMed"). Url is null when
/// the owner set no address that phones can open (Kiwix:PublicUrl); the client then shows the
/// title without a link.
/// </summary>
public sealed record ReferenceDto(string Source, string Title, string? Url);
