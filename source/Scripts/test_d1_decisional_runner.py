import unittest

import d1_decisional_runner as runner


class D1DecisionRunnerTests(unittest.TestCase):
    def test_selects_unique_track_button_inside_window(self):
        profile = {
            "confidence_threshold": 0.9,
            "target_selectors": [
                {
                    "name": "primary_track_button",
                    "automation_id": "TrackButton",
                    "type": "button",
                    "source": "uia",
                }
            ],
        }
        active_window = {"bounds": [100, 100, 600, 400]}
        elements = [
            {
                "id": "uia:button:TrackButton",
                "automation_id": "TrackButton",
                "type": "button",
                "text": "",
                "bbox": [200, 200, 180, 40],
                "visible": True,
                "enabled": True,
                "confidence": 0.98,
                "source": "uia",
            }
        ]

        selector, target, audit = runner.choose_target(elements, active_window, profile)

        self.assertEqual(selector["name"], "primary_track_button")
        self.assertEqual(target["automation_id"], "TrackButton")
        self.assertEqual(runner.bbox_center(target["bbox"]), [290, 220])
        self.assertEqual(len(audit[0]["matches"]), 1)

    def test_rejects_ambiguous_track_button(self):
        profile = {
            "confidence_threshold": 0.9,
            "target_selectors": [
                {
                    "name": "primary_track_button",
                    "automation_id": "TrackButton",
                    "type": "button",
                    "source": "uia",
                }
            ],
        }
        active_window = {"bounds": [100, 100, 600, 400]}
        element = {
            "automation_id": "TrackButton",
            "type": "button",
            "bbox": [200, 200, 180, 40],
            "visible": True,
            "enabled": True,
            "confidence": 0.98,
            "source": "uia",
        }

        with self.assertRaises(runner.RunnerAbort):
            runner.choose_target([element, dict(element)], active_window, profile)

    def test_rejects_target_outside_window(self):
        profile = {
            "confidence_threshold": 0.9,
            "target_selectors": [
                {
                    "name": "primary_track_button",
                    "automation_id": "TrackButton",
                    "type": "button",
                    "source": "uia",
                }
            ],
        }
        active_window = {"bounds": [100, 100, 300, 200]}
        elements = [
            {
                "automation_id": "TrackButton",
                "type": "button",
                "bbox": [700, 700, 180, 40],
                "visible": True,
                "enabled": True,
                "confidence": 0.98,
                "source": "uia",
            }
        ]

        with self.assertRaises(runner.RunnerAbort):
            runner.choose_target(elements, active_window, profile)

    def test_required_precondition_must_match_text(self):
        profile = {
            "confidence_threshold": 0.9,
            "required_preconditions": [
                {
                    "name": "status_waiting",
                    "automation_id": "StatusText",
                    "text_contains": "Esperando acción",
                    "required": True,
                }
            ],
        }
        elements = [
            {
                "automation_id": "StatusText",
                "type": "text",
                "text": "Esperando acción...",
                "bbox": [0, 0, 10, 10],
                "confidence": 0.98,
            }
        ]

        observed, failures = runner.collect_preconditions(elements, profile)

        self.assertEqual(len(observed), 1)
        self.assertEqual(failures, [])

    def test_visible_text_precondition_must_match_ocr_text(self):
        profile = {
            "required_visible_text": [
                {
                    "name": "ocr_fixture",
                    "text_contains": "FAST_SEMANTIC_INPUT_OK",
                    "required": True,
                }
            ]
        }
        visible_text = [
            {
                "text": "FAST_SEMANTIC_INPUT_OK",
                "bbox": [10, 10, 200, 20],
                "confidence": 0.95,
                "source": "ocr",
            }
        ]

        observed, failures = runner.collect_visible_text_preconditions(visible_text, profile)

        self.assertEqual(len(observed), 1)
        self.assertEqual(failures, [])


if __name__ == "__main__":
    unittest.main()
