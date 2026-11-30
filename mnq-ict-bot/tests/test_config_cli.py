import json
from datetime import time

import pytest

from ictbot.cli import main
from ictbot.config import StrategyConfig


def test_toml_round_trip(tmp_path):
    p = tmp_path / "c.toml"
    p.write_text('[strategy]\ntarget_points = 80\nfvg_entry = "edge"\n'
                 '[strategy.setup_b]\nentry_end = "10:05"\nenabled = false\n')
    c = StrategyConfig.load(p)
    assert c.target_points == 80 and c.fvg_entry == "edge" and c.ifvg_entry == "edge"
    assert c.setup_b.entry_end == time(10, 5) and not c.setup_b.enabled
    assert c.setup_a.entry_end == time(10, 30)


def test_bad_key_rejected():
    with pytest.raises(ValueError):
        StrategyConfig.from_dict({"targt_points": 1})


def test_example_config_loads():
    import pathlib
    c = StrategyConfig.load(pathlib.Path(__file__).parent.parent / "config.example.toml")
    assert c == StrategyConfig()  # the example documents the defaults


def test_cli_sample_and_backtest(tmp_path, capsys):
    csv = tmp_path / "s.csv"
    main(["sample", "--days", "20", "--out", str(csv)])
    main(["backtest", "--csv", str(csv), "--out", str(tmp_path / "t.csv")])
    out = capsys.readouterr().out
    stats = json.loads(out[out.index("{"):])
    assert stats["trades"] >= 0 and "net_usd" in stats


def test_csv_loader_handles_dst_offsets_and_naive_utc(tmp_path):
    from ictbot.data import load_csv
    p = tmp_path / "a.csv"
    p.write_text("timestamp,open,high,low,close,volume\n"
                 "2026-03-06T10:00:00-05:00,1,2,0.5,1.5,10\n"
                 "2026-03-09T10:00:00-04:00,1,2,0.5,1.5,10\n")
    b = load_csv(str(p))
    assert [x.ts.hour for x in b] == [10, 10]
    q = tmp_path / "b.csv"
    q.write_text("Date,Time,Open,High,Low,Close\n2026-07-01,14:00,1,2,0.5,1.5\n")
    (x,) = load_csv(str(q), tz="UTC")
    assert x.ts.hour == 10  # 14:00 UTC = 10:00 New York (EDT)
