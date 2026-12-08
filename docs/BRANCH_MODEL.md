# Branch model

The community fork keeps upstream-bound work separate from community-only work.

| Ref | Purpose |
| --- | --- |
| `upstream` | Read-only mirror of Facepunch/sbox-public master, force-updated by the nightly workflow. Never merge into it and never use it as a PR base. |
| `prs/<topic>` | Content intended for Facepunch/sbox-public. Cut from Facepunch master, not from community master. One commit per PR where possible. |
| `master` | Community integration branch: opinionated commits plus reviewed PRs. Keep it linear with squash merges. |
| `nightly` | Disposable daily replay of `master` on Facepunch master. Force-pushed. Never base work on it. |

## Local remotes

```bash
git remote add upstream https://github.com/Facepunch/sbox-public.git
git fetch upstream master
```

Use `upstream/master` for anything upstream-bound. The `upstream` branch exists for visibility only; do not confuse the branch with the remote.

## A change for Facepunch

Cut the branch from Facepunch master, never from community master. A branch cut from master carries the README and other community-only commits into the Facepunch PR.

```bash
git fetch upstream master
git switch -c prs/<topic> upstream/master
# commit one change
git push origin prs/<topic>
```

Test it against community master without polluting the upstream PR. Either open a draft companion PR from `prs/<topic>` into `master` (the Tests and Formatting workflows run on the merge commit), or build a disposable merge branch:

```bash
git switch -c test/<topic> master
git merge --no-ff prs/<topic>
```

Never merge community master into `prs/<topic>`. If upstream moves, rebase `prs/<topic>` onto `upstream/master`.

If the branch already contains community commits, a plain `git rebase upstream/master` does not remove them; it moves the whole unique set. Replay only the commits unique to the PR:

```bash
git rebase --onto upstream/master master prs/<topic>
```

That drops the community commits and leaves the topic commit on upstream. Cutting from upstream in the first place is cleaner. A regular `git pull --rebase upstream master` on a branch that contains master's commits keeps them.

Open the upstream PR by hand:

```bash
gh pr create --repo Facepunch/sbox-public --base master \
  --head sbox-community-fork:prs/<topic>
```

`GITHUB_TOKEN` cannot open a cross-repository PR. Automation must not hold a `public_repo` PAT on a repository that runs contributor code.

## Master

Master is the integration branch. Require a pull request and the `tests` and `format` checks. Keep history linear with rebase-merges or squash-merges; either preserves each PR's change without a merge commit. Merge commits are the one option that breaks the nightly replay: a default rebase drops the merge node, and content that exists only in a conflict resolution is not replayed. The current `Merge pull request #1` commit is legacy. Until master is linear, the nightly workflow uses `--rebase-merges` so a clean merge is preserved rather than silently dropped.

Do not push directly to master. Do not merge upstream into master; rebase onto upstream instead.

## Nightly

`.github/workflows/nightly.yml` runs at 03:17 UTC and on `workflow_dispatch`:

1. Fetch Facepunch master.
2. Force-update the read-only `upstream` mirror branch.
3. Rebase `master` onto the fetched upstream commit.
4. Force-push `nightly` and tag it `nightly-YYYYMMDD`.

A normal rebase replays the linear commits and drops the merge node. If every change is in a commit rather than only in a merge conflict resolution, that is a correct fresh replay. The workflow uses `--rebase-merges` while master still has merge commits.

If the rebase conflicts, the job aborts and `nightly` keeps its previous SHA. The failing commit's SHA and subject are written to the run summary and included in the ntfy alert. The alert uses the `NTFY_URL` repository secret; issues are disabled, so add that secret before relying on the schedule.

Enabling the schedule after the workflow lands on master:

```bash
gh secret set NTFY_URL
gh workflow enable nightly.yml
gh workflow run nightly.yml
```

The first run creates the `upstream` mirror and `nightly`; nothing needs to be pre-created. Scheduled workflows are disabled by default in public forks, run only from the default branch, and are disabled after 60 days of repository inactivity. The nightly push itself counts as activity, but a manual `workflow_dispatch` is the fallback.

Never base work on `nightly`: it is rewritten every day. The tag is the rollback point.

## Security

Submitted PR branches are expected to live in contributor forks, not in this repository. Cross-fork `pull_request` runs get a read-only token and no repository secrets, so `prs/<topic>` belongs in the contributor's fork. Do not give contributors write access to this repository; a same-repository branch can add a workflow that reads org-level secrets. If maintainers keep in-repo branches, they must be trusted.

Do not store a token with write access to Facepunch/sbox-public in this repository. The existing `SBOXBOT_TOKEN` path should be reviewed separately: the PR Triage workflow runs on `pull_request_target` and trusts a check-run name without verifying its producer.

## Publishing

`nightly` is a test branch, not a release source. Publish only from a tag on `master` or from an explicitly promoted commit.
