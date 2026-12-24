# Signing local builds

Windows may greet a freshly built `Compositor.App.exe` with an *unknown publisher* prompt and wait
for a click before the editor starts. The prompt is about the binary, not the app: every rebuild
produces a new, unsigned executable. Developers who launch the build often can sign it with a
certificate this machine trusts, which removes the prompt for local runs.

This is development tooling. Nothing here is needed to ship the app, and no key or certificate is
committed.

## Sign a build

From the repository root:

    powershell -ExecutionPolicy Bypass -File Windows/tools/sign-local-build.ps1

The script:

1. reuses a self-signed code-signing certificate named `CN=Compositor Dev Signing` in the current
   user's certificate store, creating it the first time;
2. trusts that certificate for the current user (`Root` and `TrustedPublisher`), which is what makes
   Windows accept the signature on this machine;
3. signs the Release and Debug `Compositor.App.exe` with it and reports the signature status.

Build only one configuration, or exclude the other:

    powershell -ExecutionPolicy Bypass -File Windows/tools/sign-local-build.ps1 -Configuration Debug

Run it again after every rebuild. If a launch still shows the prompt, the executable was rebuilt
after the last signing pass.

## Remove the trust

    powershell -ExecutionPolicy Bypass -File Windows/tools/sign-local-build.ps1 -Remove

That deletes the development certificate from the user's `Root`, `TrustedPublisher` and personal
stores. Existing binaries keep their now-untrusted signature until they are rebuilt.

## Notes

- The certificate is per machine and per user; CI never needs it.
- Signing the executable is enough for launching the editor. The sibling assemblies do not need a
  signature.
- Reputation-based protection can still be enabled while this works: the signed publisher is known
  locally, so there is nothing for the shell to ask about.
