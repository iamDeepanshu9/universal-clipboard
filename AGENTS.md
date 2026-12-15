# Repository Guidelines

## Project Structure

Universal Clipboard is a pair of desktop apps for sharing plain text between one Mac and one Windows PC. The Swift menu-bar app lives in `apps/macos` and the C# tray app lives in `apps/windows`. Keep native clipboard and interface code in its app. Update `protocol/` whenever both apps need to interpret a message or state transition differently.

## Build and Development

Use `bash scripts/macos-build.sh` to compile the Mac app and `bash scripts/macos-test.sh` to run its protocol checks. On Windows, use `dotnet build apps/windows/UniversalClipboard` for the tray app and `dotnet run --project apps/windows/ProtocolChecks` for protocol checks. Follow the README for the packaged development builds and pairing instructions.

## Coding Style

Use four-space indentation for Swift and C#. Follow Swift API conventions and use PascalCase for public C# members. Name functions for their behavior, such as `readLocalCopy` or `ReadAsync`. Keep UI callbacks short by putting transport and protocol logic in their respective files.

## Testing

Exercise both copy directions with multiline text and emoji. Verify that a remote write does not cause an echo and that reconnecting leaves both clipboards alone. The automated checks cover framing and protocol validation. Test permissions, pairing, and clipboard behavior on actual macOS and Windows desktops before a release.

## Commits and Pull Requests

Use short imperative subjects such as “Handle clipboard pause on reconnect.” In pull requests, describe the user-facing change, list the checks you ran, and link a related issue when available. Include screenshots of visible interface changes.

## Security

Require explicit peer fingerprints and encrypted transport. Keep clipboard text and private credentials out of logs and source control.
