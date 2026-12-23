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
                // The build fills index.html's preload link and import map (OverrideHtmlAssetPlaceholders) with
                // the framework's fingerprinted file names and their hashes, which change with every build of
                // the app, and differ between a local Debug build and CI's Release one. The map's integrity
                // entries are sorted by those names, so even their order varies: pin the map's content whole,
                // leaving an empty map empty.
                html = Regex.Replace(
                    html,
                    "(<script type=\"importmap\">).+?(</script>)",
                    "$1scrubbed$2",
                    RegexOptions.Singleline);
                html = Regex.Replace(
                    html,
                    @"(_framework/[\w.]+?)\.[a-z0-9]{10}\.js",
                    "$1.{fingerprint}.js");
                // boot.js preloads BlazorBoot's library module, by an absolute URL: pin the test server's port,
                // which is picked per run, and the module's fingerprint, which changes with BlazorBoot's version.
                html = Regex.Replace(
                    html,
                    @"http://localhost:\d+/(_content/BlazorBoot/BlazorBoot)\.[a-z0-9]{10}\.lib\.module\.js",
                    "http://localhost:{port}/$1.{fingerprint}.lib.module.js");
                html = Regex.Replace(
                    html,
                    "sha256-[A-Za-z0-9+/]+=*",
                    "sha256-scrubbed");
                builder.Clear();
                builder.Append(html);
            });
    }
}
