using System.Text.RegularExpressions;

static class ModuleInitializer
{
    [ModuleInitializer]
    public static void Initialize()
    {
        VerifierSettings.AddExtraSettings(_ => _.OmitTrailingIndentSpace = true);
        VerifyPlaywright.Initialize(installPlaywright: true);
        VerifierSettings.UseSsimForPng(.7);
        VerifierSettings.InitializePlugins();

        // bUnit stamps a fresh element-reference GUID on InputFile each render; pin it so component
        // snapshots stay stable. Only matches the bUnit attribute, so Playwright/text snapshots are untouched.
        VerifierSettings.ScrubLinesWithReplace(_ =>
            Regex.Replace(
                _,
                "blazor:elementreference=\"[^\"]*\"",
                "blazor:elementreference=\"scrubbed\"",
                RegexOptions.IgnoreCase));

        // Blazor's component markers are comments in the page, but the one in the title reads back as text when
        // the pretty print below parses the html, since a title cannot hold a comment. This is a line scrubber,
        // so it drops them before that.
        BlazorScrubber.ScrubCommentLines();

        // boot.js preloads BlazorBoot's library module by an absolute URL, which carries the test server's port,
        // picked per run: drop the link. The build's own link for the same file stays. It is removed as a node
        // since Verify runs its line scrubbers before the pretty print, when the link still shares a line with
        // the title.
        // Added before the scrubber below, so runs after it: that one matches the html as captured.
        HtmlPrettyPrint.All(
            nodes =>
            {
                foreach (var link in nodes.QuerySelectorAll("link[rel=modulepreload][href^=http]").ToList())
                {
                    link.Remove();
                }
            });

        // The footer carries three figures that vary from one capture to the next; pin each before the
        // page-HTML snapshot compares. The version comes from AssemblyInformationalVersion, which the SDK
        // suffixes with the build's commit SHA; the download total is measured from the browser's Resource
        // Timing data, so it tracks the published bundle's byte size; the RAM figure is the live WebAssembly
        // heap size. The component (bUnit) snapshots have no footer, so these patterns simply don't match there.
        VerifierSettings.AddScrubber(
            "html",
            builder =>
            {
                var html = Regex.Replace(
                    builder.ToString(),
                    "(<span class=\"footer-version\">).*?(</span>)",
                    "$1scrubbed$2");
                html = Regex.Replace(
                    html,
                    "(<span class=\"footer-size\"[^>]*>).*?(</span>)",
                    "$1scrubbed$2");
                html = Regex.Replace(
                    html,
                    "(<span class=\"footer-ram\"[^>]*>).*?(</span>)",
                    "$1scrubbed$2");
                // The build fills index.html's preload links and import map (OverrideHtmlAssetPlaceholders) with
                // the fingerprinted file names of the framework and BlazorBoot's module, and their hashes,
                // which change with every build of the app, and differ between a local Debug build and CI's
                // Release one. The map's integrity entries are sorted by those names, so even their order
                // varies: pin the map's content whole, leaving an empty map empty.
                html = Regex.Replace(
                    html,
                    "(<script type=\"importmap\">).+?(</script>)",
                    "$1scrubbed$2",
                    RegexOptions.Singleline);
                html = Regex.Replace(
                    html,
                    @"((?:_framework|_content/BlazorBoot)/[\w.]+?)\.[a-z0-9]{10}((?:\.lib\.module)?\.js)",
                    "$1.{fingerprint}$2");
                html = Regex.Replace(
                    html,
                    "sha256-[A-Za-z0-9+/]+=*",
                    "sha256-scrubbed");
                builder.Clear();
                builder.Append(html);
            });
    }
}
