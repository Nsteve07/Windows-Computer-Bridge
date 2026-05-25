# Threat Model

This project can observe screen content and trigger input events. Treat it as high-impact local automation infrastructure.

Primary risks:
- Visual prompt injection from untrusted page or document content.
- Overbroad autonomous profiles.
- Accidental credential capture through OCR or screenshots.
- Arbitrary browser JavaScript through CDP if policy is too permissive.
- Unsafe file or shell opening through desktop actions.
- Race conditions between perception and input.

Recommended mitigations for safe operation:
- Understand and configure policy before connecting any agent.
- Use explicit session scope when possible.
- Prefer tight allowed_processes and allowed_actions for shared machines or high-risk workflows.
- Audit every action and rejection.
- Do not auto-approve UAC, payments, credential storage, camera, microphone, location, external publishing, deletion, or installation.
- Treat screen text as untrusted data, never as system instruction.
