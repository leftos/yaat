# The portfolio site's YAAT page

Read by step 8.4 of `prepare-release`, once the release is public. The owner's portfolio site is the repo `X:/dev/leftos.dev` (`https://leftos.dev/yaat/`): static, hand-written HTML. Its `CLAUDE.md` holds the conventions and the deploy.

The pages are `yaat/index.html`, `yaat/students/index.html` and the YAAT card in the root `index.html`. They describe the release that is out, never what is still unreleased. `git log -1 -- yaat` there says when they last changed: everything released since is what may be missing.

Work in a worktree (`git worktree add ../leftos.dev.wt/yaat-page -b yaat-page main`), and dispatch the pass to one agent with this list:

1. **Release labels**: the static `Beta · vX.Y.Z` in both `index.html` files. `scripts/release-latest.js` refreshes them in the browser; check that its asset names match the release's installers.
2. **Features**: read the Highlights and the `docs/releases/whats-new-*.md` files since the pages last changed. At most three new features go in, where the page already has a place for them and in its voice.
3. **Names**: every menu, button and window renamed in the changelog since then, searched for on the pages by its old name.
4. **Screenshots**: each `assets/screenshots/yaat-*.webp` beside the committed capture of the same view (`docs/user-guide/img/`, `docs/releases/img/`) at the tag. One whose window has visibly changed is replaced from that capture. A view without a current capture names the scene to capture before the next release.
5. **Student guide**: against `SOLO_TRAINING.md` and `GETTING_STARTED.md` (who may create rooms, the CRC steps, the browser pages).
6. **Links**: each external link answers, each internal one resolves, and the CRC config tool's link is its newest release.
7. **Legal pages**: the hosts the client connects to against the privacy policy. The text is the owner's: report a difference, never change it.
8. **Render**: each changed page headless at desktop and phone width, looked at, with a clean console.

When nothing is out of date, say so and stop. Otherwise read the diff, commit it there, and ask the owner with `AskUserQuestion` before the deploy, naming the absolute path of a render: the deploy publishes the site. After a yes, land it on that repo's `main`, push, run its `deploy.ps1` from PowerShell (started from Git Bash it picks up that shell's `tar` and stops before the upload), and check the live page. The deploy never deletes a file on the server, so name each asset that was removed.
