using System.Runtime.CompilerServices;

namespace LobbyWatch;

/// <summary>UI-thread cache shared by the lobby browser and highlighted card.
/// MapReputationLookup replaces its immutable source when the underlying evidence changes.</summary>
public sealed class AdvertisedVerdicts
{
    readonly ConditionalWeakTable<AdvertisedMapReputation, EvidencePresentation> known = new();
    PresentationSettings? style;
    EvidencePresentation? unknown;

    public EvidencePresentation Get(AdvertisedMapReputation? prior, PresentationSettings settings)
    {
        if (!ReferenceEquals(style, settings))
        {
            known.Clear();
            unknown = null;
            style = settings;
        }
        if (prior == null)
            return unknown ??= PresentationPolicy.ForAdvertised(null, settings);
        if (known.TryGetValue(prior, out var result))
            return result;
        result = PresentationPolicy.ForAdvertised(prior, settings);
        known.Add(prior, result);
        return result;
    }
}
