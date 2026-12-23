namespace Wc3.SimpleApi;

internal sealed record NativeListingLayout
{
    public uint Collection { get; init; } = 0x218;
    public int CollectionSize { get; init; } = 24;
    public int BucketArray { get; init; } = 8;
    public int EntryCount { get; init; } = 16;

    public int NodeSize { get; init; } = 0x300;
    public int LinkSize { get; init; } = 16;
    public int Key { get; init; } = 8;
    public int ListingId { get; init; } = 0x10;
    public int MapProperties { get; init; } = 0x1ec;
    public int MapPropertiesSize { get; init; } = 16;
    public int AdvertisedSha1 { get; init; } = 0x1fc;
    public int MapPath { get; init; } = 0x210;
    public int MapPathSize { get; init; } = 0xae;
    public int Host { get; init; } = 0x2be;
    public int HostSize { get; init; } = 0x40;
}
