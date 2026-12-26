# Third-party licensing

Workpad's original code and documentation are licensed under the MIT license in [LICENSE](LICENSE). This does not relicense third-party code, data, or dependencies. Their respective copyright and license terms continue to apply.

## Direct runtime dependencies

| Component | Version | Upstream license and source |
| --- | --- | --- |
| AvalonEdit | 6.3.0.90 | [MIT (NuGet package metadata)](https://www.nuget.org/packages/AvalonEdit/6.3.0.90); [upstream license](https://github.com/icsharpcode/AvalonEdit/blob/master/LICENSE) |
| Markdig | 1.5.1 | [BSD-2-Clause (NuGet package metadata)](https://www.nuget.org/packages/Markdig/1.5.1); [upstream source and license](https://github.com/xoofx/markdig) |
| WeCantSpell.Hunspell | 7.0.1 | [Upstream tri-license](https://github.com/aarondandy/WeCantSpell.Hunspell/blob/main/license.txt) (MPL 1.1 / GPL 2.0 or later / LGPL 2.1 or later); [NuGet package](https://www.nuget.org/packages/WeCantSpell.Hunspell/7.0.1) |

## Bundled data

- **Public Suffix List:** `WorkNotes/Resources/public_suffix_list.dat` retains its MPL 2.0 header. The bundled source is available in this repository; the upstream version and commit are recorded in the file. See [Public Suffix List](https://publicsuffix.org/list/) and [MPL 2.0](https://www.mozilla.org/MPL/2.0/).
- **English (US) spelling dictionary:** `WorkNotes/Dictionaries/en_US.aff` identifies upstream version 4.0.5 (2026-02-01), the LGPL, maintainer Marco A.G. Pinto, and contributors Kevin Atkinson, David Bartlett, Andrew Brown, Dwayne Bailey, and Marco A.G. Pinto. The corresponding `en_US.dic` is bundled with it. See the [upstream dictionary project](https://github.com/marcoagpinto/aoo-mozilla-en-dict) and its [license](https://github.com/marcoagpinto/aoo-mozilla-en-dict/blob/master/LICENSE). Confirm the exact version-specific license and accompanying attribution/readme against the original distribution before the next package release.

The self-contained Windows package also includes .NET and WPF runtime components with their own applicable notices. Build/test dependencies are outside this direct runtime inventory.

## Distribution follow-up

This document is an initial source-level component inventory, not a complete redistribution audit or a substitute for required upstream copyright, license, source-availability, or other notices. Before the next binary release, review the exact resolved runtime dependency set and dictionary distribution, select and comply with applicable third-party license terms, and include the project license plus required third-party notices and source information in the release package. Existing release tags and artifacts are not modified by this documentation-only change.
