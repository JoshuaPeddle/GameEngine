#!/usr/bin/env python3
"""Refuses to publish unless a person has to approve it and it comes from master.

GitHub makes an environment the first time a job names it, with no protection at all, so its name alone
proves nothing. This runs before the job that names it.

usage: tools/check-release-protection.py <environment.json> <branch-policies.json>
       tools/check-release-protection.py --self-test
"""
import json
import sys


def missing(environment, policies):
    rules = environment.get("protection_rules") or []
    if not any(rule.get("type") == "required_reviewers" and rule.get("reviewers") for rule in rules):
        yield "it has no required reviewer"
    if not (environment.get("deployment_branch_policy") or {}).get("custom_branch_policies"):
        yield "any branch may use it"
    elif [(policy.get("name"), policy.get("type", "branch")) for policy in policies.get("branch_policies") or []] != [("master", "branch")]:
        yield "it is not limited to the branch master alone"


def self_test():
    reviewed = [{"type": "required_reviewers", "reviewers": [{"type": "User"}]}]
    custom = {"protected_branches": False, "custom_branch_policies": True}
    master = {"branch_policies": [{"name": "master", "type": "branch"}]}
    good = {"protection_rules": reviewed, "deployment_branch_policy": custom}
    assert not list(missing(good, master))
    assert len(list(missing({}, {}))) == 2, "as GitHub makes it by itself, or when there is none"
    assert len(list(missing({**good, "protection_rules": [{"type": "required_reviewers", "reviewers": []}]}, master))) == 1
    assert len(list(missing({**good, "protection_rules": [{"type": "wait_timer", "wait_timer": 5}]}, master))) == 1
    assert len(list(missing({**good, "deployment_branch_policy": None}, master))) == 1
    assert len(list(missing(good, {"branch_policies": [{"name": "master"}, {"name": "release/*"}]}))) == 1
    assert len(list(missing(good, {"branch_policies": [{"name": "master", "type": "tag"}]}))) == 1
    print("The check of the release protection works.")


if sys.argv[1:] == ["--self-test"]:
    self_test()
else:
    problems = list(missing(*(json.load(open(name)) for name in sys.argv[1:3])))
    if problems:
        sys.exit(f"Nothing is published: the environment 'nuget' is not protected, because {' and '.join(problems)}. docs/release-checklist.md says how to set it up.")
    print("Someone has to approve this, and it comes from master.")
