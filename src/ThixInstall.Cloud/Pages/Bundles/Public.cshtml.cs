using Microsoft.AspNetCore.Mvc;
using ThixInstall.Cloud.Business;
using ThixInstall.Shared;

namespace ThixInstall.Cloud.Pages.Bundles;

/// <summary>
/// The page of a bundle behind its link (anybody who has the link): the packed box with what is in it, the download per system, the link to pass on. It
/// never starts a download by itself.
/// </summary>
public sealed class PublicModel : AppPageModel
{
    [BindProperty(SupportsGet = true)]
    public string Token { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true, Name = "error")]
    public string? DownloadError { get; set; }

    public BundleView Bundle { get; private set; } = null!;

    public bool SignedIn => Me.IsAuthenticated;

    public bool IsAdmin => Me.IsAdmin;

    public string Link => AbsoluteUrl(ApiContract.BundlePage(Bundle.Token));

    /// <summary>Nobody gave it a name: the page says what it is instead.</summary>
    public bool IsNamed => !BundleService.IsAutomaticName(Bundle.Name);

    /// <summary>The platforms of the bundle's system the cloud has a program for (only those get a download button).</summary>
    public IReadOnlyList<string> Available { get; private set; } = [];

    public string DownloadUrl(string platform) => ApiContract.BundleDownload(Bundle.Token) + "?platform=" + platform;

    public async Task<IActionResult> OnGetAsync()
    {
        var bundle = await BundleService.ViewAsync(Db, Token, HttpContext.RequestAborted);
        if (bundle is null)
        {
            return NotFound();
        }

        Bundle = bundle;
        Available = await AgentService.AvailableAsync(Db, bundle.Os, HttpContext.RequestAborted);
        return Page();
    }
}
