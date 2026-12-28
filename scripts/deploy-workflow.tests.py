#!/usr/bin/env python3
"""Check the real workflow's event gate without credentials, SSH, or deployment."""

import ast
from pathlib import Path
import re
import unittest
from product_release import approved, catalog, propose


def evaluate_gate(expression, ref, event, merged, action="closed", base="main", approval="result"):
    """Evaluate only boolean literals/operators and equality after substituting synthetic Actions inputs."""
    expression = expression.replace('github.ref', repr(ref))
    expression = expression.replace('github.event_name', repr(event))
    expression = expression.replace('github.event.action', repr(action))
    expression = expression.replace('github.event.pull_request.base.ref', repr(base))
    expression = expression.replace('github.event.pull_request.merged', repr(merged))
    expression = expression.replace('needs.verify.outputs.approved_sha', repr(approval))
    expression = expression.replace('github.sha', repr('result'))
    expression = expression.replace('&&', ' and ').replace('||', ' or ')
    expression = re.sub(r'!(?!=)', ' not ', expression).strip()

    def visit(node):
        """Reject executable Python, unknown Actions contexts, and unsupported operators fail-closed."""
        if isinstance(node, ast.Constant) and type(node.value) in (str, bool, type(None)):
            return node.value
        if isinstance(node, ast.BoolOp) and isinstance(node.op, (ast.And, ast.Or)):
            values = [bool(visit(value)) for value in node.values]
            return all(values) if isinstance(node.op, ast.And) else any(values)
        if isinstance(node, ast.UnaryOp) and isinstance(node.op, ast.Not):
            return not visit(node.operand)
        if isinstance(node, ast.Compare) and len(node.ops) == 1 and isinstance(node.ops[0], ast.Eq):
            return visit(node.left) == visit(node.comparators[0])
        raise AssertionError('Unsupported workflow gate syntax: ' + type(node).__name__)

    return bool(visit(ast.parse(expression, mode='eval').body))


class DeploymentWorkflowTests(unittest.TestCase):
    """Only an owner-approved, verified merge can reach the Production environment."""

    @classmethod
    def setUpClass(cls):
        """Read the tracked workflow, never a copied test expression or production configuration."""
        cls.workflow = (Path(__file__).resolve().parents[1] / '.github/workflows/deploy-production.yml').read_text(encoding='utf-8')
        cls.deploy = cls.workflow.split('\n  deploy:\n', 1)[1]
        cls.gate = re.search(r'^    if: (.+)$', cls.deploy, re.MULTILINE).group(1)

    def test_event_matrix(self):
        """Exercise absent push inputs, manual verification, PRs, feature branches and unrelated events."""
        cases = [
            ('refs/heads/main', 'push', None, False),
            ('refs/heads/main', 'pull_request', True, True),
            ('refs/heads/feature', 'push', None, False),
            ('refs/tags/v1', 'push', None, False),
            ('refs/heads/main', 'workflow_dispatch', False, False),
            ('refs/heads/main', 'workflow_dispatch', True, False),
            ('refs/heads/feature', 'workflow_dispatch', False, False),
            ('refs/pull/1/merge', 'pull_request', False, False),
            ('refs/heads/main', 'pull_request', False, False),
            ('refs/heads/main', 'schedule', False, False),
        ]
        for ref, event, merged, expected in cases:
            with self.subTest(ref=ref, event=event, merged=merged):
                self.assertEqual(expected, evaluate_gate(self.gate, ref, event, merged))
        for change in (dict(action="opened"), dict(base="feature"), dict(approval=""), dict(approval="other")):
            self.assertFalse(evaluate_gate(self.gate, "refs/heads/main", "pull_request", True, **change))

    def test_offline_handover_uses_published_host_before_approving_artifact(self):
        """The same Linux binary that will be activated must understand both configuration layouts."""
        gate = self.workflow.split("name: Run full isolated release gate", 1)[1].split("name: Preserve", 1)[0]
        probe = 'scripts/host-handover.tests.py "$RUNNER_TEMP/verified-release/publish/Adminbot"'
        self.assertLess(gate.index("scripts/verify-release.sh"), gate.index(probe))
        self.assertLess(gate.index(probe), gate.index("archive_sha256="))

    def test_discovery_and_execution_evidence_for_each_suite_is_retained(self):
        """Nested results must remain available for review even when a later suite fails."""
        evidence = self.workflow.split("name: Preserve release-gate test evidence", 1)[1].split("if-no-files-found:", 1)[0]
        self.assertIn("if: always()", evidence)
        for path in ("suites.txt", "test-results/**/discovered-tests.txt", "test-results/**/*.trx"):
            self.assertIn("/verified-release/" + path, evidence)

    def test_failed_verification_cannot_be_bypassed(self):
        """GitHub's needs/success semantics must prevent failed tests from reaching Production."""
        self.assertRegex(self.deploy, r'(?m)^    needs: verify$')
        self.assertNotIn('always()', self.gate)
        self.assertNotIn('continue-on-error:', self.workflow)
        self.assertIn('environment:\n      name: production', self.deploy)
        self.assertIn('artifact-ids: ${{ needs.verify.outputs.artifact_id }}', self.deploy)
        self.assertIn('ARCHIVE_SHA256: ${{ needs.verify.outputs.archive_sha256 }}', self.deploy)
        self.assertIn('cancel-in-progress: false', self.workflow)

    def test_no_dispatch_override(self):
        self.assertNotIn("inputs.verify_only", self.workflow)
        self.assertIn("branches: ['**']", self.workflow)
        self.assertIn("types: [opened, synchronize, reopened, closed]", self.workflow)
        self.assertIn("--promote", self.workflow)

    def test_proposal_and_reviewed_catalog(self):
        self.assertEqual("2.0.0", propose("1.0.0", "feat: x\nfix(api)!: y"))
        self.assertEqual("2.0.0", propose("1.0.0", "feat: x\nBREAKING CHANGE: y"))
        self.assertEqual("1.1.0", propose("1.0.0", "fix: x\nfeat(bot): y"))
        self.assertEqual("1.0.1", propose("1.0.0", "fix: x"))
        version, entries = catalog()
        self.assertIn(version, entries)

    def test_approval_bound_to_exact_head_and_current_merge_result(self):
        # Merge commit, squash commit and rebased tip differ from PR head. Parent count is immaterial.
        head = "a" * 40
        for strategy, sha in [("merge", "1" * 40), ("squash", "2" * 40), ("rebase", "3" * 40)]:
            with self.subTest(strategy=strategy):
                repo = {"full_name": "HamedSanaei/3xui-bot"}
                pr = {"merged": True, "merged_at": "2026-12-01T14:00:00Z", "merge_commit_sha": sha,
                      "base": {"ref": "main", "repo": repo}, "head": {"sha": head, "repo": repo}}
                event = {"action": "closed", "pull_request": pr}
                review = {"body": "approve-release 1.2.0 " + head, "updated_at": "2026-12-01T13:59:59Z",
                          "user": {"login": "HamedSanaei", "type": "User"}}
                self.assertTrue(approved(event, sha, "1.2.0", [review], sha))
                self.assertFalse(approved(event, sha, "1.2.0", [review], head))
                self.assertFalse(approved(event, head, "1.2.0", [review], head))
                self.assertFalse(approved(event, sha, "1.2.1", [review], sha))
                for edit in (dict(body="approve-release 1.2.0 " + sha), dict(updated_at=pr["merged_at"]),
                             dict(user={"login": "somebody", "type": "User"})):
                    self.assertFalse(approved(event, sha, "1.2.0", [dict(review, **edit)], sha))


if __name__ == '__main__':
    unittest.main()
