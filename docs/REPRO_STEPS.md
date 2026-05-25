# Reproduction Steps

Basic smoke:
1. Run compiled/V_0.0.0.0.30_semantic_gauntlet_ocr_line_click/WindowsComputerBridge.exe --version
2. Run compiled/V_0.0.0.0.30_semantic_gauntlet_ocr_line_click/WindowsComputerBridge.exe --self-test

Package verification:
1. Run review_context/packaging_scripts/verify-review-package.ps1 against the ZIP.
2. Confirm status is passed, blocked_count is 0, missing_required is empty, provider_hits is empty, secret_hits is empty, private_path_hits is empty.
