# Documentation files

Everything the site needs lives under `docs/`; only the logos stay at the repository root, in `images/`. The site is generated with DocFX from `docs/docfx.json`:

- The `metadata` section generates the API reference into `docs/api/` from the four non-test projects (`Core`, `Emitters`, `CLI`, `Fuzzer`) that live at the repository root (`"src": ".."`), using their XML doc comments.
- The `build` section renders `index.md`, `toc.yml`, and everything under `articles/` into `docs/_site/` with the `modern` template (the only template with built-in mermaid support), plus the local `docfx-template/` folder, with search enabled. The custom template only carries `public/main.css`, which constrains the header logo (`#logo`) to the top bar, since the SVG's intrinsic size is 1570x400.

All of those paths are relative to `docs/`, so the config can be invoked from anywhere:

```
dotnet tool install --global docfx
docfx docs/docfx.json
```

Then serve the output locally, for example:

```
python3 -m http.server 8080 --directory docs/_site
```

and open http://localhost:8080/. A ready-made `docs/Dockerfile` does both steps and serves the site with nginx on port 8080. Its build context is the repository root, since the API reference is generated from the C# projects there:

```
docker build -f docs/Dockerfile -t hydronium-docs .
docker run --rm -p 8080:8080 hydronium-docs
```

The published site is hosted at https://hydronium.obfuscator.fr.

Notes on the configuration:

- Articles use ```` ```mermaid ```` fenced blocks for diagrams; the modern template renders them client-side, no extra setup needed.
- The logos live in `images/` at the repository root, declared under `resource` with `"src": ".."`: `images/logo.svg` (with the H3O wordmark) is wired as `_appLogoPath` for the header, and `images/logo-icon.svg` (the bare ion, without the wordmark) as `_appFaviconPath` for the tab icon. Because the header logo already contains the H3O text, `_appName` is set to an empty string so the header shows the logo without a duplicate text label; `_appTitle` still sets the browser tab title.
- `docs/api/` and `docs/_site/` are gitignored; only the sources (`docfx.json`, `index.md`, `toc.yml`, `articles/`, `docfx-template/`, `Dockerfile`, `docker/`, `Dockerfile.dockerignore`) and the root `images/` are committed. The README stays the repository-facing quickstart.

## License

The documentation is licensed under the MIT License; the full text is in [articles/LICENSE.md](../LICENSE.md). The site footer carries the copyright line and links to [github.com/1suite](https://github.com/1suite). The repository `LICENSE` also licenses the source code under MIT.
