#!/usr/bin/env python3
"""Persist and enforce one initial Sol-high attempt + at most 3 retries per stable task ID.

Usage:
  python3 .codex/scripts/eco_retry_budget.py attempt --task TASK-001
  python3 .codex/scripts/eco_retry_budget.py status --task TASK-001
  python3 .codex/scripts/eco_retry_budget.py finish --task TASK-001 --result success

The script enforces budget only when called before attempts. It does not intercept Codex
spawn_agent; see README and AGENTS.md. State is under .agent-reports/economy/.
"""
import argparse
import json
import os
from pathlib import Path
import sys
from datetime import datetime, timezone

STATE = Path('.agent-reports/economy/.escalation-state.json')
MAX_ATTEMPTS = 4

def utc_now():
    return datetime.now(timezone.utc).isoformat(timespec='seconds')

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(dest='cmd', required=True)
    for command in ('attempt', 'status', 'finish'):
        p = sub.add_parser(command)
        p.add_argument('--task', required=True, help='Immutable original task identifier')
        if command == 'finish':
            p.add_argument('--result', choices=('success', 'failed'), required=True)
    args = parser.parse_args()
    task = args.task.strip()
    if not task or len(task) > 120 or not all(c.isalnum() or c in '._-' for c in task):
        parser.error('task must be 1..120 chars: letters, digits, period, underscore or dash')
    STATE.parent.mkdir(parents=True, exist_ok=True)
    lockpath = STATE.with_suffix('.lock')
    try:
        fd = os.open(str(lockpath), os.O_CREAT | os.O_EXCL | os.O_WRONLY, 0o600)
    except FileExistsError:
        print('LOCKED: another retry-budget operation is active; do not bypass', file=sys.stderr)
        return 3
    try:
        with os.fdopen(fd, 'w') as lock:
            lock.write(f'pid={os.getpid()} at={utc_now()}\n')
        try:
            state = json.loads(STATE.read_text(encoding='utf-8')) if STATE.exists() else {}
            record = state.get(task, {'attempts': 0, 'state': 'open', 'events': []})
            if args.cmd == 'status':
                print(json.dumps({'task':task, 'attempts':record['attempts'],
                                  'remaining':max(0, MAX_ATTEMPTS-record['attempts']),
                                  'state':record['state']}, ensure_ascii=False))
                return 0
            if args.cmd == 'attempt':
                if record['state'] != 'open' or record['attempts'] >= MAX_ATTEMPTS:
                    print(json.dumps({'task':task, 'allowed':False, 'attempts':record['attempts'],
                                      'remaining':0, 'state':record['state']}, ensure_ascii=False))
                    return 2
                record['attempts'] += 1
                record['events'].append({'action':'attempt','number':record['attempts'],'at':utc_now()})
                state[task] = record
                allowed = True
            else:
                if record['attempts'] == 0:
                    print('Cannot finish an escalation that has not started',file=sys.stderr)
                    return 2
                record['state'] = args.result
                record['events'].append({'action':'finish','result':args.result,'at':utc_now()})
                state[task] = record
                allowed = None
            tmp = STATE.with_name(STATE.name + f'.tmp-{os.getpid()}')
            tmp.write_text(json.dumps(state,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
            os.replace(tmp,STATE)
            print(json.dumps({'task':task,'allowed':allowed,'attempts':record['attempts'],
                              'remaining':max(0,MAX_ATTEMPTS-record['attempts']),
                              'state':record['state']},ensure_ascii=False))
            return 0
        finally:
            try: lockpath.unlink()
            except FileNotFoundError: pass
    except BaseException:
        try: lockpath.unlink()
        except FileNotFoundError: pass
        raise

if __name__ == '__main__':
    raise SystemExit(main())
