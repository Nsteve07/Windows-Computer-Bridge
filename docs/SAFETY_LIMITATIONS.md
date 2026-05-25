# Safety Limitations

This package is not a claim of complete autonomous safety.

Do not use it with banking, payments, wallets, production credentials, private accounts, real customer data, or irreversible workflows unless you intentionally accept the risk and fully control the connected agent.

Known areas requiring further review:
- CDP JavaScript execution policy.
- desktop.open_path and desktop.open_url policy.
- window.close policy.
- capture backend reliability under multi-monitor, HDR, DPI scaling, UAC, elevated windows, and protected content.
- OCR confidence handling because Windows.Media.Ocr does not provide per-word confidence.
