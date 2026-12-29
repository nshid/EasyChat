# File Sharing & Resume

## Sending Files

- **Drag & Drop**: Drag one or more files from Explorer/Finder onto the **Chat** panel.
- **File Picker**: Click **Send File** next to the message box and select one or more files.
- **Confirmation & Progress**: The recipient is prompted to accept or decline (unless **Auto-accept & save incoming files** is enabled in **Settings**). Both sides see real-time transfer progress, and either side can cancel mid-transfer.

## Chunked Transfers & Resuming Interrupted Downloads

Files are streamed in **64 KB (`65,536`-byte) chunks** into a `.part` staging file inside `%LocalAppData%\EasyChat\Temp\` (or `~/.easychat/temp` on macOS/Linux):

- Each `.part` file is keyed by the file's **SHA-256 prefix + filename**.
- If a connection drops mid-transfer, **the `.part` file is preserved** instead of being discarded.
- When you reconnect and re-send the same file, the receiver reports its `ResumeOffset` in `FileOfferResponse`, and the sender **resumes streaming from that exact byte offset**—transferring only the remaining bytes.
- Once all bytes arrive, EasyChat verifies the **full-file SHA-256 digest** before marking the transfer complete.
- Explicitly clicking **Cancel** or **Delete** removes the `.part` file.
