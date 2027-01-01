namespace FFOne
{
    // Match the dedicated layers in TagManager. A camera and a directional
    // light must have disjoint masks for URP to exclude that light entirely.
    internal static class CameraLayers
    {
        internal const int Ship = 28;
        internal const int Portrait = 29;
        internal const int Nano = 30;
        internal const int Avatar = 31;
        internal const int PreviewMask = (1 << Portrait) | (1 << Nano) | (1 << Avatar);
        internal const int WorldMask = ~(PreviewMask | (1 << Ship));
    }
}
