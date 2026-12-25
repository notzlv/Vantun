# Showcase assets

The artwork is generated locally, without a network dependency or a browser at runtime. The two READMEs use GitHub-compatible linked images. No SVG uses scripts, remote fonts or remote images.

- **App mark:** the 256 px PNG frame of [Vantun's installed app icon](../../../Assets/icons/output.ico), extracted without redrawing it.
- **Icons:** [Google Material Design Icons](https://github.com/google/material-design-icons/tree/10ecc14790612ca8fd164e3f4ffe9c16fc50d5b7), Material Icons Rounded, 24 px. The original SVG files and their commit, paths and SHA-256 digests are in [the manifest](../material/manifest.json). [Apache-2.0 license](../material/LICENSE). The original glyphs are displayed without decorative backplates. Text, backgrounds and layout were created for Vantun. Icons are scaled and coloured without drawing replacement glyphs.
- **Screenshots:** actual isolated Vantun Beta 3 WinUI views with synthetic server names and illustrative check results, in Russian and English. The framed thumbnail crops a copy only at display time; clicking opens the unmodified 1024 × 820 PNG. Four distinct palettes: Liquid Glass Dark, Material You Light, AMOLED Dark and Classic Dark.
- **Appearance:** locally generated neutral graphite and light gray panels. The optional silver signal crosses the V mark once. Static hero images are the default fallback, and users who request reduced motion receive the static source.
- **Badges:** live GitHub values through Shields.io. The version badge includes prereleases. Windows CI links to the repository's actual `ci.yml` workflow; release downloads link to GitHub's download counter. Cached previews may show a previous release until the next release is published.

Rebuild and validate offline from the repository root with Node.js:

```sh
node release/generate-showcase.cjs
node release/verify-showcase.cjs
```

To render an HTML preview without contacting any service, put the four actual Shields snapshots for each language into an external review folder at `badges/badge-{ru|en}-{0..3}.svg`; if omitted, the preview uses text labels, not invented numbers. Run `node release/preview-showcase.cjs <review-folder>` and open the generated local HTML. This is a local rendering of the content, not a screenshot of a published GitHub page.
