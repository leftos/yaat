# YAAT-4014 replay bubbles mock: rebuild the shots

The approved look is lane A of `index.html`; the `at-*.html` pages are its frames at the named replay seconds. The rendered shots are not committed (over 1 MB); rebuild them with:

```bash
uv run ~/.claude/tools/mock-shot/mock_shot.py docs/plans/canvases/yaat-4014-replay-bubbles/index.html .tmp/mocks/yaat-4014-replay-bubbles/shots
```
