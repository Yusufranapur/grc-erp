using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace GRC.Web.Controllers;

/// <summary>
/// Apple Universal Links: iOS fetches this file (via Apple's CDN) to decide
/// which links on this domain open the G&amp;R mobile app instead of Safari.
/// Must be anonymous, un-redirected, and served as application/json.
///
/// Matching rule: ERP record links are hash-based (<c>/#slug/{id}</c>), so we
/// claim only fragments containing a slash. The portal root, the login page,
/// plain <c>#dashboard</c> navigation and external <c>/share/{token}</c> pages
/// all keep opening in the browser.
/// </summary>
[ApiController]
public class WellKnownController : ControllerBase
{
    // Team A33B945VRV + bundle com.gnr.enterprise (see GRC-Mobile ios/Runner).
    private const string Aasa = """
    {
      "applinks": {
        "apps": [],
        "details": [
          {
            "appIDs": ["A33B945VRV.com.gnr.enterprise"],
            "components": [
              { "/": "/", "#": "*/*", "comment": "record links #slug/id open the app" }
            ]
          }
        ]
      },
      "webcredentials": {
        "apps": ["A33B945VRV.com.gnr.enterprise"]
      }
    }
    """;

    [AllowAnonymous]
    [HttpGet("/.well-known/apple-app-site-association")]
    [HttpGet("/apple-app-site-association")]
    public IActionResult AppleAppSiteAssociation() => Content(Aasa, "application/json");
}
