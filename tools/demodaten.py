"""Erzeugt fünf Wochen realistische Vorführdaten für alle Arbeitsplätze der Demo-Grunddaten
(8 Maschinen, 2 Handarbeitsplätze): Aufträge, Stillstände mit maschinenspezifischen Gründen, Ausschuss,
Mengenmeldungen, Prozess- und Energiedaten, offene Aufgaben.

Aufruf: python tools/demodaten.py <Datenverzeichnis>
Das Verzeichnis muss vorher einmal mit Includis:DemoData=true gestartet worden sein (Grunddaten).
"""
import json, os, random, sys, uuid, datetime as dt

D = sys.argv[1] if len(sys.argv) > 1 else "data-dev"
DAYS = int(sys.argv[2]) if len(sys.argv) > 2 else 35
random.seed(7)
UTC = dt.timezone.utc
NOW = dt.datetime.now(UTC).replace(microsecond=0)
START = (NOW - dt.timedelta(days=DAYS)).replace(hour=5, minute=0, second=0)  # 06:00 Berlin (Winterzeit)


def load(n):
    p = f"{D}/{n}.json"
    return json.load(open(p)) if os.path.exists(p) else []


def save(n, v):
    json.dump(v, open(f"{D}/{n}.json", "w"), ensure_ascii=False)


def iso(t):
    return t.isoformat()


def gid():
    return str(uuid.uuid4())


def secs(ts):
    h, m, s = ts.split(":")
    return int(h) * 3600 + int(m) * 60 + float(s)


plant = load("Plant")[0]["id"]
machines = {m["number"]: m for m in load("Machine")}
reasons = {r["code"]: r["id"] for r in load("DowntimeReason")}
scrap_reasons = {r["code"]: r["id"] for r in load("ScrapReason")}
users = [u["id"] for u in load("User") if u["login"] != "admin"]
articles = {a["number"]: a for a in load("Article")}
tools = {t["number"]: t for t in load("Tool")}
plans = load("MaintenancePlan")

# Profil je Arbeitsplatz: (Artikel, Werkzeug, Kavität), Störneigung, Gründe, Ausschussgründe, Leistung.
P, S, G, H = ["STO", "WKZ", "WBR", "BAND", "MAT", "PER"], ["STO", "WKZ", "WBR", "MAT"], ["STO", "GRAN", "MAT", "WKZ"], ["TEIL", "PER"]
profiles = {
    "M01": dict(jobs=[("4711-01", "WZ-100"), ("4711-02", "WZ-101")], long=1 / 140, unbooked=0.2, slow=1.04, setup=(25, 45), reasons=P, scrap=["GRAT", "MASS"]),
    "M02": dict(jobs=[("4711-02", "WZ-101"), ("4711-01", "WZ-100")], long=1 / 90, unbooked=0.45, slow=1.07, setup=(30, 60), reasons=P, scrap=["GRAT", "OBER"]),
    "M03": dict(jobs=[("4711-01", "WZ-100"), ("4800-05", "WZ-140")], long=1 / 200, unbooked=0.15, slow=1.02, setup=(20, 35), reasons=P, scrap=["GRAT"]),
    "M04": dict(jobs=[("4800-05", "WZ-140")], long=1 / 160, unbooked=0.2, slow=1.03, setup=(30, 50), reasons=P, scrap=["MASS"]),
    "M05": dict(jobs=[("4800-05", "WZ-140")], long=1 / 220, unbooked=0.1, slow=1.02, setup=(15, 30), reasons=S, scrap=["GRAT"]),
    "M06": dict(jobs=[("4800-05", "WZ-140")], long=1 / 120, unbooked=0.3, slow=1.05, setup=(15, 30), reasons=S, scrap=["GRAT", "MAT"]),
    "M07": dict(jobs=[("5200-10", "WZ-210")], long=1 / 160, unbooked=0.1, slow=1.03, setup=(40, 70), reasons=G, scrap=["EINF", "OBER"]),
    "M08": dict(jobs=[("5300-02", "WZ-220")], long=1 / 180, unbooked=0.15, slow=1.04, setup=(45, 75), reasons=G, scrap=["EINF"]),
}
weights = {"STO": 4, "WKZ": 3, "WBR": 1, "BAND": 2, "MAT": 2, "PER": 1, "GRAN": 3, "TEIL": 2}

orders, events, scrapb, assigns, bookings, tasks = [], [], [], [], [], []
signals = {}
order_no = [24100]


def spec_cycle(art, tool, machine):
    """Wie SpecService: spezifischste Vorgabe, sonst Artikel."""
    best, weight = None, -1
    for s in load("ProductionSpec"):
        if s.get("articleId") not in (None, art["id"]) or s.get("toolId") not in (None, tool["id"] if tool else None) or s.get("machineId") not in (None, machine["id"]):
            continue
        if s.get("groupId") is not None or s.get("targetCycle") is None:
            continue
        w = (8 if s.get("articleId") else 0) + (4 if s.get("toolId") else 0) + (2 if s.get("machineId") else 0)
        if w > weight:
            best, weight = s, w
    return secs(best["targetCycle"]) if best else secs(art["targetCycle"])


def spec_mult(art, tool):
    for s in load("ProductionSpec"):
        if s.get("multiplier") and s.get("toolId") in (None, tool["id"]) and s.get("articleId") in (None, art["id"]) and s.get("machineId") is None and s.get("groupId") is None:
            return s["multiplier"]
    return tool["multiplier"]


def sig(m, t, kind, value, channel=None):
    signals.setdefault(m["id"], []).append({"machineId": m["id"], "timestamp": iso(t), "kind": kind, "value": value, "channel": channel})


def pick(codes):
    codes = [c for c in codes if c in reasons]
    r = random.uniform(0, sum(weights[c] for c in codes))
    for c in codes:
        r -= weights[c]
        if r <= 0:
            return c
    return codes[0]


def new_order(m, art, tool, qty, status, cycle, mult, due=None, seq=None):
    order_no[0] += 1
    o = {"id": gid(), "plantId": plant, "number": f"FA-{order_no[0]}", "articleId": art["id"], "machineId": m["id"], "targetQuantity": qty,
         "targetCycle": str(dt.timedelta(seconds=cycle)), "multiplier": mult, "toolId": tool["id"] if tool else None, "source": "Erp", "status": status,
         "operation": "10", "dueDate": iso(due) if due else None, "reportedGood": None, "transferredSetupParts": 0, "sequence": seq, "plannedSetupMinutes": 40}
    orders.append(o)
    return o


def ev(o, m, t, status, reason=None):
    events.append({"id": gid(), "orderId": o["id"], "machineId": m["id"], "timestamp": iso(t), "status": status, "userId": random.choice(users), "reasonId": reason})


def simulate(no, end_state):
    m = machines[no]
    p = profiles[no]
    molding = no in ("M07", "M08")
    t = START
    energy = 1000.0 + random.uniform(0, 500)
    state = {"next": t, "temp_off": 0.0}
    rate_run, rate_idle = (22 if molding else 15), (6 if molding else 3.5)
    base = 270 if molding else 205
    step = dt.timedelta(seconds=120)

    def tick(until, run):
        while state["next"] <= until:
            sig(m, state["next"], "Process", round(base + state["temp_off"] + (random.gauss(0, 2.5) if run else -12 + random.gauss(0, 2)), 1), "Temperatur")
            sig(m, state["next"], "Process", round(energy, 3), "Energie")
            state["next"] += step

    def stop(start, minutes, code):
        nonlocal energy, t
        end = start + dt.timedelta(minutes=minutes)
        sig(m, start, "Running", 0)
        tick(end, False)
        energy += rate_idle * minutes / 60
        if code:
            assigns.append({"id": gid(), "machineId": m["id"], "start": iso(start), "end": iso(end), "reasonId": reasons[code], "userId": random.choice(users)})
        t = end

    idx = 0
    sundays = set()
    while t < NOW:
        an, tn = p["jobs"][idx % len(p["jobs"])]
        idx += 1
        art, tool = articles[an], tools[tn]
        cyc, mult = spec_cycle(art, tool, m), spec_mult(art, tool)
        hours = random.uniform(7, 16)
        qty = int(hours * 3600 / cyc * mult / 100) * 100
        last = t + dt.timedelta(hours=hours * 1.25) > NOW
        if last:
            qty = int(qty * 1.6)
        o = new_order(m, art, tool, qty, "Finished", cyc, mult, due=t + dt.timedelta(hours=hours * 1.6))
        ev(o, m, t, "Setup")
        setup_min = random.uniform(*p["setup"])
        if last and end_state == "setup":
            o["status"] = "Setup"
            setup_min = max(5, (NOW - t).total_seconds() / 60 - 1)
        stop(t, setup_min * 0.85, "RUE")
        sig(m, t, "Running", 1)
        for _ in range(random.randint(4, 10)):
            t += dt.timedelta(seconds=cyc * 1.5)
            sig(m, t, "Stroke", 1)
        stop(t, setup_min * 0.15, "RUE")
        if o["status"] == "Setup":
            break
        ev(o, m, t, "Production")
        produced = 0
        sig(m, t, "Running", 1)
        while produced < qty and t < NOW:
            loc = t + dt.timedelta(hours=1)
            if no in ("M04", "M06", "M08") and loc.weekday() == 6 and loc.date() not in sundays and loc.hour >= 6:
                sundays.add(loc.date())
                end = (loc.replace(hour=6, minute=0, second=0) + dt.timedelta(days=1)) - dt.timedelta(hours=1)
                ev(o, m, t, "Interrupted", reasons["AM"])
                stop(t, (min(end, NOW) - t).total_seconds() / 60, "AM")
                ev(o, m, t, "Production")
                sig(m, t, "Running", 1)
                continue
            state["temp_off"] = 24 if (no == "M02" and NOW - dt.timedelta(hours=30) < t < NOW - dt.timedelta(hours=29, minutes=20)) else 0
            worse = no == "M02" and t > NOW - dt.timedelta(days=3)
            r = random.random()
            if r < p["long"] * (2.2 if worse else 1) * cyc / 60:
                code = None if random.random() < p["unbooked"] else ("WKZ" if worse and random.random() < 0.6 else pick(p["reasons"]))
                stop(t, random.uniform(6, 45), code)
                sig(m, t, "Running", 1)
                continue
            if r < (p["long"] + 0.012) * cyc / 60:
                stop(t, random.uniform(20, 55) / 60, None)
                sig(m, t, "Running", 1)
                continue
            c = cyc * random.gauss(p["slow"], 0.025)
            if no == "M03" and NOW - dt.timedelta(hours=5) < t < NOW - dt.timedelta(hours=4, minutes=40):
                c = cyc * 1.25
            t += dt.timedelta(seconds=c)
            tick(t, True)
            energy += rate_run * c / 3600
            sig(m, t, "Stroke", 1)
            sig(m, t, "CycleTime", round(c, 2))
            produced += mult
        if t >= NOW or last:
            o["status"] = "Production"
            o["dueDate"] = iso(NOW + dt.timedelta(hours=6 if no == "M02" else random.uniform(16, 30)))
            if end_state == "stopped":
                start = NOW - dt.timedelta(minutes=25)
                signals[m["id"]] = [s for s in signals[m["id"]] if s["timestamp"] < iso(start)]
                sig(m, start, "Running", 0)
            break
        ev(o, m, t, "Finished")
        n = max(1, int(produced * random.uniform(0.004, 0.02)))
        scrapb.append({"id": gid(), "orderId": o["id"], "machineId": m["id"], "timestamp": iso(t - dt.timedelta(minutes=5)), "quantity": n,
                       "reasonId": scrap_reasons.get(random.choice(p["scrap"])), "userId": random.choice(users)})
        if random.random() < 0.3:
            stop(t, random.uniform(15, 25), "WAR")
    for i, h in enumerate([30, 64]):
        an, tn = p["jobs"][(idx + i) % len(p["jobs"])]
        art, tool = articles[an], tools[tn]
        new_order(m, art, tool, int(random.uniform(3, 9)) * 1000, "Created", spec_cycle(art, tool, m), spec_mult(art, tool), due=NOW + dt.timedelta(hours=h), seq=10 * (i + 1))


def simulate_manual():
    """Handarbeitsplätze H01/H02: Aufträge laufen oft auf beiden Plätzen zugleich, Mengen per Meldung."""
    h1, h2 = machines["H01"], machines["H02"]
    art = articles["6100-01"]
    per_part = secs(art["targetCycle"])
    t = START
    while t < NOW:
        local = t + dt.timedelta(hours=1)
        if local.weekday() >= 5:  # Montage nur Mo–Fr
            t += dt.timedelta(hours=8)
            continue
        hours = random.uniform(10, 20)
        both = random.random() < 0.6
        qty = int(hours * 3600 / per_part * (2 if both else 1) * 0.9 / 10) * 10
        last = t + dt.timedelta(hours=hours) > NOW
        o = new_order(h1, art, None, qty, "Finished", per_part, 1, due=t + dt.timedelta(hours=hours * 1.4))
        places = [h1, h2] if both else [random.choice([h1, h2])]
        o["machineId"] = places[0]["id"]
        end = min(NOW, t + dt.timedelta(hours=hours))
        for k, w in enumerate(places):
            start = t + dt.timedelta(minutes=10 * k)
            ev(o, w, start, "Production")
            cur = start
            while cur < end:
                nxt = min(end, cur + dt.timedelta(minutes=15))
                if random.random() < 0.04 and nxt < end:  # Teile fehlen / Pause
                    ev(o, w, cur, "Interrupted", reasons[pick(H)])
                    cur = cur + dt.timedelta(minutes=random.uniform(10, 30))
                    ev(o, w, cur, "Production")
                    continue
                parts = max(0, int((nxt - cur).total_seconds() / per_part * random.gauss(0.88, 0.06)))
                if parts:
                    bookings.append({"id": gid(), "orderId": o["id"], "machineId": w["id"], "timestamp": iso(nxt), "quantity": parts, "userId": random.choice(users)})
                cur = nxt
            if not last:
                ev(o, w, end, "Finished")
        if last:
            o["status"] = "Production"
            o["dueDate"] = iso(NOW + dt.timedelta(hours=20))
            break
        t = end + dt.timedelta(minutes=random.uniform(20, 90))
    new_order(h1, art, None, 300, "Created", per_part, 1, due=NOW + dt.timedelta(hours=40), seq=10)


for no in profiles:
    simulate(no, "stopped" if no == "M02" else "setup" if no == "M07" else "running")
simulate_manual()

tasks = [
    {"id": gid(), "machineId": machines["M02"]["id"], "createdAt": iso(NOW - dt.timedelta(hours=29, minutes=58)), "kind": "ProcessLimit",
     "title": "M02: Temperatur außerhalb der Toleranz (229,4 °C)", "details": "Grenzen 180 bis 225 °C", "state": "Open", "sourceKey": "process-demo"},
    {"id": gid(), "machineId": machines["M03"]["id"], "createdAt": iso(NOW - dt.timedelta(hours=4, minutes=58)), "kind": "CycleTolerance",
     "title": "M03: Taktzeit 5 Takte außerhalb der Toleranz", "details": "Soll 8 s ± 10 %, zuletzt 10,0 s", "state": "Open", "sourceKey": "cycle-demo"},
    {"id": gid(), "machineId": machines["M01"]["id"], "createdAt": iso(NOW - dt.timedelta(hours=2)), "kind": "Manual",
     "title": "Abstreifer nachstellen", "details": "Grat an Kante B, Schichtleiter", "state": "Open"},
]
for p in plans:
    no = next(n for n, m in machines.items() if m["id"] == p["machineId"])
    p["lastDoneAt"] = iso(NOW - dt.timedelta(days={"M01": 3.2, "M03": 2.4}.get(no, random.uniform(0.5, 2))))

for mid, lst in signals.items():
    lst.sort(key=lambda s: s["timestamp"])
    folder = f"{D}/signals/{mid.replace('-', '')}"
    os.makedirs(folder, exist_ok=True)
    by_day = {}
    for s in lst:
        by_day.setdefault(s["timestamp"][:10], []).append(s)
    for day, items in by_day.items():
        with open(f"{folder}/{day}.jsonl", "w") as f:
            for s in items:
                f.write(json.dumps(s, ensure_ascii=False) + "\n")

save("ProductionOrder", orders)
save("OrderEvent", events)
save("ScrapBooking", scrapb)
save("DowntimeAssignment", assigns)
save("ProductionBooking", bookings)
save("ShopfloorTask", tasks)
save("MaintenancePlan", plans)
settings = load("SystemSettings") or [{"id": "00000000-0000-0000-0000-000000000001"}]
settings[0]["terminalLogin"] = "PersonnelNumber"
save("SystemSettings", settings)
print(len(orders), "Aufträge,", sum(len(v) for v in signals.values()), "Signale,", len(bookings), "Mengenmeldungen")
