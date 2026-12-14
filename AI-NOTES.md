# AI notes

## Tool and instructions

- Claude Code (Claude Opus 5.5), in the desktop app.
- Standing instructions for the assistant: [AGENTS.md](AGENTS.md).

## Key prompts

1. The assessment brief, `capacity-config.json` and `order-messages.json` were attached in full, with
   a request to take on the task. The brief served as the specification.

Claude then worked from that brief without further prompts: it wrote the code, the tests, the
README and this file, and ran the checks below.

## Where AI helped

- Working out the expected outcome of each supplied message before writing the processor, then
  turning that list into a test.
- Spotting the cases hidden in the data: the clock change between m-011 and m-012, the time zone
  difference between m-007 and m-009, and the override and shut-off on the same date.
- Writing the concurrency tests, the SQL and the repetitive message validation.

## Where AI was wrong or needs a human decision

- No supplied message came out differently from the hand-worked expectation.
- The choices below are judgement calls that the brief does not settle. Claude picked them, and they
  are listed as open questions in the README:
  - a shut-off also reports both capacity codes;
  - a rejected update releases the earlier reservation;
  - invalid messages are dead-lettered without telling OMS.
- The concurrency tests take a few seconds. SQLite allows one writer, and waiting writers sleep
  between attempts. This was kept as a documented trade-off, not tuned away.

## How the output was verified

- 45 automated tests, including 40 orders released at the same moment through two processors against
  a real database file.
- Six deliberate bugs were introduced one at a time, and the tests failed for each one:

  | Deliberate bug | Failing tests |
  |---|---|
  | Transaction removed | 3 |
  | Update counts its own earlier load | 1 |
  | Older versions no longer ignored | 5 |
  | Order exactly at the cutoff rejected | 2 |
  | Fixed UTC-5 offset instead of store time zone | 3 |
  | Earliest schedule used instead of latest | 3 |

- The service was run, killed and restarted. Committed load stayed the same and the event count
  stayed at 13.
