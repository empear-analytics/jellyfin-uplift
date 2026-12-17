"""Run the narrow mutation queue (Windows lane) from Acceptance/mutation-table.tsv.

Batches: files of one project, suites unioned (cap 25 suites, 90k span characters), in table order.
Per batch: Stryker with the suite lane (JELLYFIN_MUTATION_SUITES) and the character-span patterns;
results go to ../../../coverage/narrow/<batch>-results.md. Stops at the first failed batch.
Usage: python narrow_queue.py [comma-separated batch indexes]   (default: cheapest first, batch 0 last)
"""
import csv, collections, json, os, re, shutil, subprocess, sys, time
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.abspath(os.path.join(HERE, '..', '..', '..'))  # F:\Code\refactoring_cases\jellyfin
TABLE = os.path.join(HERE, '..', '..', 'tests', 'Jellyfin.Server.Integration.Tests', 'Acceptance', 'mutation-table.tsv')
OUT = os.path.join(ROOT, 'mutation', 'narrow')
NOTES = os.path.join(ROOT, 'coverage', 'narrow')
BATCH_PREFIX = os.environ.get('NARROW_PREFIX', 'q')
os.makedirs(OUT, exist_ok=True); os.makedirs(NOTES, exist_ok=True)

ACC = os.path.join(HERE, '..', '..', 'tests', 'Jellyfin.Server.Integration.Tests', 'Acceptance')

def suite_deps():
    # suites whose classes are used by other suites (helpers) must be compiled along with them
    import glob
    names = {os.path.basename(f)[:-len('AcceptanceTests.cs')] for f in glob.glob(os.path.join(ACC, '*AcceptanceTests.cs'))}
    dep = {}
    for n in names:
        src = open(os.path.join(ACC, n + 'AcceptanceTests.cs'), encoding='utf-8').read()
        dep[n] = {m for m in names if m != n and re.search(r'\b' + m + r'AcceptanceTests\b', src)}
    return dep

def closure(suites):
    dep, out, todo = suite_deps(), set(), list(suites)
    while todo:
        x = todo.pop()
        if x not in out:
            out.add(x); todo.extend(dep.get(x, ()))
    return out

def proj(f):
    p = f.split('/')
    return '/'.join(p[:2]) if p[0] == 'src' else p[0]

def batches():
    rows = [r for r in csv.DictReader(open(TABLE, encoding='utf-8'), delimiter='\t') if r['suites'].strip()]
    # local overrides (suites added or replaced since the table was made) and tasks already finished
    ovp = os.path.join(ROOT, 'coverage', 'narrow-overrides.json')
    ov = json.load(open(ovp)) if os.path.exists(ovp) else {}
    done = set(ov.get('done', []))
    for e in ov.get('extra', []):  # local rows for files without a table id: {task,file,suites,mutate}
        rows.append(dict(task=e['task'], file=e['file'], smelly_lines='0', smelly_reached='0', n='0', suites=e['suites'], mutate=e['mutate']))
    for r in rows:
        o = ov.get('suites', {}).get(r['task'])
        if o:
            base = set() if 'set' in o else set(r['suites'].split())
            r['suites'] = ' '.join(sorted(base | set(o.get('set', [])) | set(o.get('add', []))))
    rows = [r for r in rows if r['task'] not in done]
    for r in rows:
        r['chars'] = sum(int(b) - int(a) for a, b in re.findall(r'\{(\d+)\.\.(\d+)\}', r['mutate']))
    by = collections.OrderedDict()
    for r in rows:
        by.setdefault(proj(r['file']), []).append(r)
    out = []
    for pj, rs in by.items():
        cur, suites, chars = [], set(), 0
        for r in rs:
            s2 = suites | set(r['suites'].split())
            if cur and (len(s2) > 25 or chars + r['chars'] > 90000):
                out.append((pj, cur, suites)); cur, suites, chars = [], set(), 0
                s2 = set(r['suites'].split())
            cur.append(r); suites = s2; chars += r['chars']
        if cur:
            out.append((pj, cur, suites))
    return out

def summarize(batch_id, rep, rows):
    r = json.load(open(rep))
    lines = [f'# narrow batch {batch_id}', '']
    for row in rows:
        name = row['file'].split('/')[-1]
        d = [v for k, v in r['files'].items() if k.replace('\\', '/').endswith('/' + row['file'].split('/', 1)[-1]) or k.replace('\\', '/').endswith('/' + name)]
        if not d:
            lines.append(f"{row['task']} {name}: no mutants"); continue
        ms = d[0]['mutants']
        c = collections.Counter(m['status'] for m in ms)
        k = c['Killed'] + c['Timeout']; tot = k + c['Survived'] + c['NoCoverage']
        score = f'{100.0 * k / tot:.1f}%' if tot else 'n/a'
        sv = sorted({(m['location']['start']['line'], m['mutatorName'], m['status']) for m in ms if m['status'] in ('Survived', 'NoCoverage')})
        lines.append(f"{row['task']} {name}: {score} ({k} killed, {c['Survived']} surv, {c['NoCoverage']} nocov, {c['CompileError']} compile err)")
        lines.append('  survivors: ' + '; '.join(f'{l} {m}{" (nocov)" if s == "NoCoverage" else ""}' for l, m, s in sv))
    open(os.path.join(NOTES, f'{batch_id}-results.md'), 'w', encoding='utf-8').write('\n'.join(lines) + '\n')

def main():
    bs = batches()
    if len(sys.argv) > 1:
        order = [int(x) for x in sys.argv[1].split(',')]
    else:  # cheapest first; the batch with DtoService (28 suites) last
        order = sorted(range(len(bs)), key=lambda i: (i == 0, sum(r['chars'] for r in bs[i][1])))
    print(len(bs), 'batches, order', order, flush=True)
    for i in order:
        pj, rows, suites = bs[i]
        bid = f'{BATCH_PREFIX}{i:02d}'
        while os.path.exists(os.path.join(NOTES, 'PAUSE')):  # recordings or other work need an idle machine
            time.sleep(30)
        rep = os.path.join(OUT, bid, 'reports', 'mutation-report.json')
        if os.path.exists(rep):
            print(bid, 'done already', flush=True); continue
        csproj = pj.split('/')[-1] + '.csproj'
        env = dict(os.environ, JELLYFIN_MUTATION_SUITES=';'.join(sorted(closure(suites))))
        env.pop('JELLYFIN_MUTATION_LANE', None)
        tmp = os.path.join(os.environ.get('LOCALAPPDATA', ''), 'Temp', 'jf-mut')
        env['TEMP'] = env['TMP'] = tmp
        shutil.rmtree(tmp, ignore_errors=True); os.makedirs(tmp, exist_ok=True)
        cfg = json.load(open(os.path.join(HERE, 'narrow.json')))
        cfg['stryker-config']['project'] = csproj
        cfgp = os.path.join(HERE, f'narrow-{bid}.json')
        json.dump(cfg, open(cfgp, 'w'), indent=2)
        cmd = ['dotnet', 'stryker', '-f', os.path.basename(cfgp), '-O', os.path.join(OUT, bid), '--skip-version-check', '-L', '-V', 'debug']
        for row in rows:
            cmd += ['-m', row['mutate']]
        t0 = time.time()
        print(bid, pj, len(rows), 'files', len(suites), 'suites', flush=True)
        with open(os.path.join(NOTES, f'{bid}.log'), 'w', encoding='utf-8') as lg:
            subprocess.run(cmd, cwd=HERE, env=env, stdout=lg, stderr=subprocess.STDOUT)
        os.remove(cfgp)
        shutil.rmtree(tmp, ignore_errors=True)
        if not os.path.exists(rep):
            print(bid, 'FAILED, no report; stopping', flush=True); sys.exit(1)
        summarize(bid, rep, rows)
        print(bid, 'done in', int((time.time() - t0) / 60), 'min', flush=True)

if __name__ == '__main__':
    main()
