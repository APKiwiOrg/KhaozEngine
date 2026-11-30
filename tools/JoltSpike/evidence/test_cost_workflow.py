from pathlib import Path
import re
import unittest


class CostWorkflowContracts(unittest.TestCase):
    def test_cost_job_uploads_scoring_before_starting_attribution(self):
        workflow = Path(__file__).resolve().parents[3] / ".github/workflows/m3-jolt-campaign.yml"
        job = workflow.read_text().split("\n  cost:\n", 1)[1]
        steps = re.split(r"(?m)^      - ", job)
        scoring = [index for index, step in enumerate(steps)
                   if 'run-cost.sh "$PWD/stage/scoring" scoring' in step]
        uploads = [index for index, step in enumerate(steps)
                   if "uses: actions/upload-artifact@" in step and "path: stage/scoring/" in step]
        attribution = [index for index, step in enumerate(steps)
                       if 'run-cost.sh "$PWD/stage/cost" attribution' in step]
        self.assertEqual((len(scoring), len(uploads), len(attribution)), (1, 1, 1))
        self.assertLess(scoring[0], uploads[0])
        self.assertLess(uploads[0], attribution[0])
