"""Measure warm round trips, excluding setup, waits, rendering and verification."""
import json
import math
import time


def benchmark(call, window, url, samples):
    def measure(name, action, validate):
        durations, sizes, errors, visits = [], [], 0, []
        for _ in range(samples):
            start = time.perf_counter()
            try:
                data = action()
                duration = (time.perf_counter() - start) * 1000
                validate(data)
            except (AssertionError, RuntimeError) as err:
                errors += 1
                print(name, 'failure:', str(err)[:100])
                continue
            durations.append(duration)
            sizes.append(len(json.dumps(data, ensure_ascii=False, separators=(',', ':')).encode()))
            if 'visitedNodes' in data:
                visits.append(data['visitedNodes'])

        def percentile(values, p):
            return round(sorted(values)[math.ceil(len(values)*p)-1], 2) if values else None

        print('BENCH', json.dumps(dict(tool=name, n=samples, errors=errors,
              p50ms=percentile(durations, .50), p95ms=percentile(durations, .95),
              p50StateBytes=percentile(sizes, .5), p50Nodes=percentile(visits, .5))), flush=True)
        assert not errors, name

    def validate(data):
        assert data.get('url') == url
        assert any(row['label'] == 'Test input' for row in data['controls'])
        assert any(row['label'] == 'Check value' for row in data['controls'])

    def preview(data):
        validate(data)
        assert data["preview"] and data["visitedNodes"] <= 80
        assert "snapshot" not in data
        assert all("actions" not in c and "id" not in c for c in data["controls"])

    print("Benchmark", "long list" if url.endswith("/next") else "initial form")
    for limit in (350, 20):
        measure(f'desk_inspect(limit={limit})', lambda: call('desk_inspect', window=window, limit=limit), validate)
    measure('desk_inspect(limit=20,previewNodes=80)',
            lambda: call('desk_inspect', window=window, limit=20, previewNodes=80), preview)
