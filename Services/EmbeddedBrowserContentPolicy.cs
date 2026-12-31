using System;

namespace ChartAnalysis.Services;

public static class EmbeddedBrowserContentPolicy
{
    private static readonly string[] BlockedHosts =
    {
        "doubleclick.net",
        "googlesyndication.com",
        "googleadservices.com",
        "adservice.google.com",
        "google-analytics.com",
        "googletagmanager.com",
        "googletagservices.com",
        "amazon-adsystem.com",
        "taboola.com",
        "outbrain.com",
        "criteo.com",
        "criteo.net",
        "adsrvr.org",
        "pubmatic.com",
        "rubiconproject.com",
        "openx.net",
        "casalemedia.com",
        "scorecardresearch.com",
        "quantserve.com",
        "moatads.com",
        "adsafeprotected.com",
        "hotjar.com"
    };

    private static readonly string[] BlockedPathMarkers =
    {
        "/pagead",
        "/adserver",
        "/ads/",
        "/advert",
        "/gtag/js",
        "/gpt.js",
        "/analytics.js",
        "/tracking/",
        "/collect?"
    };

    public static bool IsBlockedRequest(string? uri)
    {
        if (string.IsNullOrWhiteSpace(uri))
        {
            return false;
        }

        if (!Uri.TryCreate(uri.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var host = parsed.Host.TrimEnd('.');
        foreach (var blockedHost in BlockedHosts)
        {
            if (string.Equals(host, blockedHost, StringComparison.OrdinalIgnoreCase)
                || host.EndsWith("." + blockedHost, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var absolutePath = parsed.AbsolutePath;
        var pathAndQuery = parsed.PathAndQuery;
        foreach (var marker in BlockedPathMarkers)
        {
            var haystack = marker == "/collect?" ? pathAndQuery : absolutePath;
            if (haystack.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    public const string ContentCleanupScript = """
        (function () {
          try {
            if (typeof window.__chartAnalysisCleanup === "function") {
              window.__chartAnalysisCleanup();
              return;
            }
            if (window.__chartAnalysisCleaned) { return; }
            window.__chartAnalysisCleaned = true;
            var styleId = "__chartAnalysisCleanupStyle";
            var selectors = [
              "ins.adsbygoogle",
              "[id^=\"google_ads\"]",
              "iframe[src*=\"doubleclick\"]",
              "iframe[src*=\"googlesyndication\"]",
              "[data-ad-slot]",
              "[class*=\"ad-slot\" i]",
              "[class*=\"advertisement\" i]",
              "[class*=\"ad-container\" i]",
              "[id*=\"ad-container\" i]",
              "[class*=\"sponsored\" i]",
              "[class*=\"paywall\" i]",
              "[id*=\"paywall\" i]",
              "[class*=\"regwall\" i]",
              "[class*=\"login-wall\" i]",
              "[class*=\"registration-wall\" i]",
              "[class*=\"consent\" i]",
              "[id*=\"consent\" i]",
              "[class*=\"cookie-banner\" i]",
              "[id*=\"cookie-banner\" i]",
              "[class*=\"gdpr\" i]",
              "[aria-modal=\"true\"]"
            ];
            var running = false;
            var observer = null;
            function addStyle() {
              if (document.getElementById(styleId)) { return; }
              var parent = document.head || document.documentElement;
              if (!parent) { return; }
              var style = document.createElement("style");
              style.id = styleId;
              style.type = "text/css";
              style.appendChild(document.createTextNode(selectors.join(",") + "{display:none !important;visibility:hidden !important;opacity:0 !important;}"));
              parent.appendChild(style);
            }
            function ensureObserver() {
              if (observer || !window.MutationObserver || !document.documentElement) { return; }
              observer = new window.MutationObserver(function () { run(); });
              observer.observe(document.documentElement, { childList: true, subtree: true });
            }
            function removeMatches() {
              for (var i = 0; i < selectors.length; i++) {
                var nodes;
                try { nodes = document.querySelectorAll(selectors[i]); } catch (e) { continue; }
                for (var j = nodes.length - 1; j >= 0; j--) {
                  var n = nodes[j];
                  if (n && n.parentNode) { n.parentNode.removeChild(n); }
                }
              }
            }
            function cleanRoots() {
              var roots = [document.documentElement, document.body];
              for (var i = 0; i < roots.length; i++) {
                if (roots[i] && roots[i].style) {
                  roots[i].style.setProperty("overflow", "auto", "important");
                  roots[i].style.setProperty("position", "static", "important");
                }
              }
            }
            function removeOverlays() {
              if (!document.body || !window.getComputedStyle) { return; }
              var all = document.body.querySelectorAll("*");
              for (var i = all.length - 1; i >= 0; i--) {
                var el = all[i];
                if (!el || !el.parentNode) { continue; }
                var cs;
                try { cs = window.getComputedStyle(el); } catch (e) { continue; }
                if (!cs) { continue; }
                var pos = cs.position;
                if (pos !== "fixed" && pos !== "sticky") { continue; }
                var z = parseInt(cs.zIndex, 10);
                if (isNaN(z) || z < 999) { continue; }
                var text = el.textContent || "";
                if (text.length < 200) { el.parentNode.removeChild(el); }
              }
            }
            function run() {
              if (running) { return; }
              running = true;
              try {
                addStyle();
                removeMatches();
                cleanRoots();
                removeOverlays();
                ensureObserver();
              } catch (e) {
              }
              running = false;
            }
            window.__chartAnalysisCleanup = run;
            run();
            if (document.readyState === "loading") {
              document.addEventListener("DOMContentLoaded", run, false);
            }
            window.addEventListener("load", run, false);
            window.setTimeout(run, 1000);
            window.setTimeout(run, 3000);
          } catch (e) {
          }
        })();
        """;
}
