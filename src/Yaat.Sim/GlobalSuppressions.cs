[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Security",
    "CA5351:Do Not Use Broken Cryptographic Algorithms",
    Justification = "MD5 is the precompute cache key format, not a security boundary.",
    Scope = "type",
    Target = "~T:Yaat.Sim.Data.Airport.Precompute.GeoJsonMd5"
)]
