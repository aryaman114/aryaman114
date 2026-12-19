#!/usr/bin/env python3
"""Monte Carlo for the MGC session plan: plug in YOUR backtest numbers.

Example:
    python3 monte_carlo.py --win-rate 0.47 --risk 200 --drawdown 3000
    python3 monte_carlo.py --win-rate 0.45 --risk 100 --accounts 2 --drawdown 2000

Day model (matches the strategy's daily rules):
  * --setup-prob   chance a valid setup appears on a given day
  * trade 1 targets --target-r R with a 1R stop
  * if trade 1 loses, --second-prob chance of a second valid setup
  * stop after a win or after 2 losses (max 2 trades/day)
Sizing: stop distance uniform in [--stop-min, --stop-max] dollars of gold
price; contracts = min(--max-qty, floor(risk / (stop * $10))).
Costs: --fee round-turn per contract, 1 tick ($1) entry slippage per contract,
plus 1 tick stop slippage on losers.
"""
import argparse
import random
import statistics


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("--win-rate", type=float, default=0.45)
    p.add_argument("--target-r", type=float, default=2.0)
    p.add_argument("--risk", type=float, default=200, help="risk per trade per account ($)")
    p.add_argument("--accounts", type=int, default=1, help="identical copy-traded accounts")
    p.add_argument("--drawdown", type=float, default=3000, help="trailing drawdown per account ($)")
    p.add_argument("--max-qty", type=int, default=10)
    p.add_argument("--stop-min", type=float, default=2.0)
    p.add_argument("--stop-max", type=float, default=10.0)
    p.add_argument("--setup-prob", type=float, default=0.70)
    p.add_argument("--second-prob", type=float, default=0.50)
    p.add_argument("--fee", type=float, default=1.0)
    p.add_argument("--days", type=int, default=21, help="trading days per month")
    p.add_argument("--runs", type=int, default=3000, help="simulated 6-month periods")
    p.add_argument("--seed", type=int, default=1)
    a = p.parse_args()
    rnd = random.Random(a.seed)

    def trade_pnl(won, stop):
        qty = min(a.max_qty, int(a.risk // (stop * 10)))
        risk = qty * stop * 10
        return (a.target_r * risk - (a.fee + 1) * qty) if won else (-risk - (a.fee + 2) * qty)

    months, trades, breaches = [], [], 0
    for _ in range(a.runs):
        eq = peak = 0.0
        hit = False
        for _m in range(6):
            month_pnl, n = 0.0, 0
            for _d in range(a.days):
                if rnd.random() >= a.setup_prob:
                    continue
                for k in range(2):
                    if k == 1 and rnd.random() >= a.second_prob:
                        break
                    won = rnd.random() < a.win_rate
                    x = trade_pnl(won, rnd.uniform(a.stop_min, a.stop_max))
                    n += 1
                    month_pnl += x * a.accounts
                    eq += x
                    peak = max(peak, eq)
                    hit = hit or (peak - eq >= a.drawdown)
                    if won:
                        break
            months.append(month_pnl)
            trades.append(n)
        breaches += hit

    months.sort()
    pct = lambda q: months[int(q * (len(months) - 1))]
    print(f"Win rate {a.win_rate:.0%} | {a.target_r}R target | ${a.risk:.0f} risk x {a.accounts} account(s)")
    print(f"  trades per month (avg)          {statistics.mean(trades):6.1f}")
    print(f"  monthly P&L  mean / median      ${statistics.mean(months):7,.0f} / ${statistics.median(months):,.0f}")
    print(f"  monthly P&L  5th / 95th pct     ${pct(0.05):7,.0f} / ${pct(0.95):,.0f}")
    print(f"  months >= $900                  {sum(m >= 900 for m in months) / len(months):6.0%}")
    print(f"  losing months                   {sum(m < 0 for m in months) / len(months):6.0%}")
    print(f"  6-month chance of hitting the ${a.drawdown:,.0f} drawdown: {breaches / a.runs:.1%}")


if __name__ == "__main__":
    main()
