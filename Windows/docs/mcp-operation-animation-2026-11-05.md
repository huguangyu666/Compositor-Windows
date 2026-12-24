# MCP operation animation — November 5, 2026

## Implemented

- Text creation, PNG layer import and layer duplication show a virtual AI cursor dragging from
  the target's top-left to its bottom-right. A purple frame and badge show the actual width × height
  in document pixels. Content is published after the frame reaches its bounds.
- Layer transforms interpolate from their original placement. Selection, mask and adjustment
  operations highlight their target. Multiple changes use a combined frame; batches and rapid
  consecutive requests use compact feedback rather than repeating a full cursor gesture.
- The overlay maps through the current viewport every frame, including rotated layers. It does
  not move the real mouse, take focus, intercept input, change document pixels, or add history.
- **View > AI Operation Animation** defaults on and is remembered locally. Windows animation
  settings disable movement and the animation wait. Background/minimized windows have a bounded
  fallback, so the operation does not depend on receiving a display frame.
- Text, adjustment, layout and batch requests prepare their normal validated result before the
  animation. Commit checks source identity, history, metadata, selection, surface revisions and
  protection. Each request still publishes one Undo; saving during preview preserves the correct
  clean saved state after Undo. Document changes retire the visual and reject stale publication.
- Creation/layer requests revalidate their target before joining the serial render input queue
  and again inside the callback. A document switched during preview returns an error promptly
  instead of queuing an action for the retired document and waiting for its deadline.

The shared project format and MCP tool parameters are unchanged. Existing cloud-generation
feedback is separate; this delivery adds local MCP editing feedback.

## Verification

- Debug and Release App builds: zero warnings and errors.
- Full solution test run: Renderer **40 passed**, App.Infrastructure **153 passed**, Core
  **2121 passed / 1 failed**. The failure was the existing Gaussian B08 allocation gate,
  `RetainedWindowReusesCapacityAcrossDifferentBlurPasses`: 7904 allocated bytes against `<4096`,
  with the same buffers retained. Its isolated rerun passed; a complete Core rerun then passed
  **2122/2122**. Rendering code and that threshold were not changed.
- Focused `EditorAutomationTests`: **11 passed**, covering exact prepared bounds, delayed
  publication, single-use commit, one Undo, batch aliases, intervening edits/selection/pixel
  revisions/locks, and save-during-preview dirty-state restoration.
- Final Debug App with a real stdio MCP server: **6/6 AI probe groups passed**, using simulated
  cloud responses. The animation checks cover partial cursor progress before content/history,
  exact 400×300 bounds, viewport zoom/pan alignment, compact batches, reduced motion, disabled
  feedback, and rejection of both text creation and layer transforms when their document changes.
- The expanded probe first failed on document retirement (`mcp-activity-20261105-b`): the old
  document's queued action was discarded and the RPC waited until timeout. The pre-queue target
  check fixes that root cause. The final probe requires both retirement cases to return within
  two seconds; the complete six-group run finished in 11.219 seconds.
- `git diff --check` passed. No paid image request was made. This is focused verification of
  this feature, not a new full `verify-all -Level app` or clean-machine distribution acceptance.

Final process evidence: `artifacts/probe-evidence/mcp-activity-20261105-c-process.json` and
`mcp-activity-20261105-c-42292.report.json`. The recorded source base is
`74ef461b2979c9b25fd4816e7b49b702d33c0218`, with `productTreeDirty=true` because the tested feature
was not yet committed. The evidence preserves the tested assembly hashes. Earlier failed probe
and Gaussian test outcomes above remain part of the verification record.
