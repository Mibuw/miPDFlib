using System.Buffers.Binary;
using System.Text;

namespace MiPdf.Graphics;

/// <summary>
/// The printing condition a document is prepared for (output intent): the identifier of the characterized printing
/// condition, e.g. "FOGRA39" from the ICC registry, and its ICC output profile. Required for PDF/X (see
/// <see cref="PdfDocument.XConformance"/>); for PDF/A it replaces the built-in sRGB output intent.
/// </summary>
/// <remarks>
/// miPDFlib does not ship printing profiles: use the one of your print shop or of the printing condition, e.g. the
/// profiles of the ICC registry (color.org) or the ECI. Device colors that do not match the profile are mapped by
/// saving where the standard allows it (RGB colors with a CMYK profile become sRGB colors through DefaultRGB); the
/// checkers report the rest.
/// </remarks>
public sealed class PdfOutputIntent
{
    private readonly byte[]? _profile;

    /// <summary>An output intent with an embedded ICC profile.</summary>
    /// <param name="profile">The ICC profile of the printing condition (gray, RGB or CMYK; PDF/X requires an output profile).</param>
    /// <param name="outputConditionIdentifier">
    /// The printing condition, e.g. "FOGRA39" or "CGATS TR 006" (a name of the ICC registry, then also set
    /// <see cref="RegistryName"/>), or a name of your own.
    /// </param>
    /// <exception cref="ArgumentException">The data is not an ICC profile, or not one for gray, RGB or CMYK.</exception>
    public PdfOutputIntent(byte[] profile, string outputConditionIdentifier)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputConditionIdentifier);
        if (profile.Length < 132 || Encoding.ASCII.GetString(profile, 36, 4) != "acsp"
            || BinaryPrimitives.ReadUInt32BigEndian(profile) is var size && (size < 132 || size > profile.Length))
            throw new ArgumentException("The data is not an ICC profile.", nameof(profile));
        Components = Encoding.ASCII.GetString(profile, 16, 4) switch
        {
            "GRAY" => 1,
            "RGB " => 3,
            "CMYK" => 4,
            var space => throw new ArgumentException(
                $"The profile is for the color space '{space.Trim()}'; an output intent needs a gray, RGB or CMYK profile.", nameof(profile)),
        };
        DeviceClass = Encoding.ASCII.GetString(profile, 12, 4);
        _profile = (byte[])profile.Clone();
        OutputConditionIdentifier = outputConditionIdentifier;
    }

    private PdfOutputIntent(string outputConditionIdentifier)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputConditionIdentifier);
        OutputConditionIdentifier = outputConditionIdentifier;
        Components = 4;
        DeviceClass = "prtr";
    }

    /// <summary>
    /// A CMYK printing condition of the ICC registry, referenced by its name without an embedded profile, e.g.
    /// "FOGRA39". Allowed for PDF/X-1a only; PDF/X-3, PDF/X-4 and PDF/A need the profile.
    /// </summary>
    /// <param name="outputConditionIdentifier">The name in the ICC registry.</param>
    /// <param name="outputCondition">A description for people, e.g. "Coated FOGRA39 (ISO 12647-2:2004)".</param>
    public static PdfOutputIntent Registered(string outputConditionIdentifier, string? outputCondition = null) =>
        new(outputConditionIdentifier) { RegistryName = "http://www.color.org", OutputCondition = outputCondition };

    /// <summary>The printing condition (/OutputConditionIdentifier).</summary>
    public string OutputConditionIdentifier { get; }

    /// <summary>A description of the printing condition for people (/OutputCondition).</summary>
    public string? OutputCondition { get; init; }

    /// <summary>The registry that defines <see cref="OutputConditionIdentifier"/> (/RegistryName), e.g. "http://www.color.org".</summary>
    public string? RegistryName { get; init; }

    /// <summary>Further information (/Info); <see cref="OutputCondition"/> or the identifier if not set.</summary>
    public string? Info { get; init; }

    /// <summary>True if the output intent has an embedded ICC profile.</summary>
    public bool HasProfile => _profile != null;

    /// <summary>The number of colorants of the printing condition: 1 (gray), 3 (RGB) or 4 (CMYK).</summary>
    public int Components { get; }

    /// <summary>Returns a copy of the ICC profile, or null if there is none.</summary>
    public byte[]? GetProfile() => (byte[]?)_profile?.Clone();

    /// <summary>The device class of the profile ("prtr" for output profiles, "mntr" for displays, ...).</summary>
    internal string DeviceClass { get; }

    internal byte[]? Profile => _profile;
}
