using System.ComponentModel.DataAnnotations;

namespace DalcoBackend.Services;

public class EmailOptions
{
    public const string SectionName = "Email";
    public const string ApiKeyName = "RESEND_API_KEY";

    /// <summary>Sender, "Name &lt;address&gt;". The domain must be verified in Resend.</summary>
    [Required] public string From { get; set; } = "";

    /// <summary>Where users reach this API. Links use this, not the request's Host header, which a client can forge.</summary>
    [Required] [Url] public string PublicBaseUrl { get; set; } = "";

    /// <summary>Refuse login until the user has confirmed their email address.</summary>
    public bool RequireVerified { get; set; } = true;
}
