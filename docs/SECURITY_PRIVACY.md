# Security and Privacy Requirements

- Local-first. No account or cloud service is needed for core operation.
- Do not collect or transmit diagnostic, sensor, game or usage data by default.
- Do not request administrator rights at startup.
- Use least privilege and explain permission requests at the point of need.
- Treat executable paths, imported files, metadata, process names, logs and device strings as untrusted input.
- Validate imported configuration and prevent path traversal when importing/exporting.
- Store secrets only if a future explicitly approved feature genuinely requires them; never commit them.
- Do not download and execute arbitrary scripts or drivers.
- Do not inject into games, read protected game memory, bypass anti-cheat or alter security settings.
- Destructive or system-wide actions require preview, explicit approval, logging and a rollback path.
- Provide controls to export and delete local app data.
- Maintain third-party notices and verify licenses for every shipped dependency and bundled binary.
