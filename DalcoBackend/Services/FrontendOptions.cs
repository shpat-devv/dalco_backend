using System.ComponentModel.DataAnnotations;

namespace DalcoBackend.Services;

public class FrontendOptions
{
    public const string SectionName = "Frontend";

    /// <summary>
    /// Address of the website, e.g. https://dalco.example.com. Browsers there may call the API (CORS) and email
    /// link pages point back to it. Empty: no other origin is allowed and the pages have no link.
    /// </summary>
    [Url]
    public string? Url
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value) ? null : value; //Avoid crash on empty frontend url          
    }

    /// <summary>Scheme, host and port only, as browsers send it in the Origin header.</summary>
    public string? Origin => string.IsNullOrWhiteSpace(Url) ? null : new Uri(Url).GetLeftPart(UriPartial.Authority);
}