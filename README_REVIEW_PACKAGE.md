# WindowsComputerBridge Sanitized Review Package

Package: WindowsComputerBridge_Sanitized_Review_20260525_213453Z
Created UTC: 2026-05-25T21:34:54.5758715Z

Included:
- source/src: WindowsComputerBridge and DummyApp source code without build intermediates or backup source trees.
- source/Scripts: QA scripts that do not contain private local paths.
- source/profiles: generic profiles only plus safe_example.profile.json.
- source/test_pages: local browser fixtures.
- compiled/V_0.0.0.0.30_semantic_gauntlet_ocr_line_click: selected compiled WindowsComputerBridge artifact without PDB.
- docs: review summary, build instructions, reproduction steps, threat model, security notes, privacy notes, and limitations.
- metadata: manifest and SHA256 hashes.

Excluded:
- business-specific profiles, supplier configurations, and similar private operational material.
- logs, evidence, screenshots, browser profiles, caches, old zips, databases, backups, bin/obj, Git metadata, private paths, and common secret patterns.

Review note:
This is a sanitized working-tree package, not a clean tagged release.
