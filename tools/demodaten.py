"""Erzeugt fünf Wochen realistische Demodaten für Vorführungen und Screenshots (4 Maschinen, Aufträge, Stillstände, Prozess- und Energiedaten)."""
import json, os, random, sys, uuid, datetime as dt

# Aufruf: python tools/demodaten.py <Datenverzeichnis>
# Das Verzeichnis muss vorher einmal mit Includis:DemoData=true gestartet worden sein (Grunddaten).
D = sys.argv[1] if len(sys.argv) > 1 else "data-dev"
random.seed(7)
UTC = dt.timezone.utc
NOW = dt.datetime.now(UTC).replace(microsecond=0)
START = (NOW - dt.timedelta(days=35)).replace(hour=5, minute=0, second=0)  # 06:00 Berlin


def load(n):
    p = f"{D}/{n}.json"
    return json.load(open(p)) if os.path.exists(p) else []


def save(n, v):
    json.dump(v, open(f"{D}/{n}.json", "w"), ensure_ascii=False)


def iso(t):
    return t.isoformat()


def gid():
    return str(uuid.uuid4())


plant = load("Plant")[0]["id"]
machines = load("Machine")
reasons = {r["code"]: r["id"] for r in load("DowntimeReason")}
scraps = [r["id"] for r in load("ScrapReason")]
users = load("User")
werker = next(u["id"] for u in users if u["login"] == "werker")
articles = load("Article")
tools = load("Tool")
channels = load("ProcessChannel")
plans = load("MaintenancePlan")

# Stammdaten ergänzen
m1, m2 = sorted(machines, key=lambda m: m["number"])
m1["name"], m2["name"] = "Presse 1 (Bruderer 60 t)", "Presse 2 (Bruderer 60 t)"
def machine(num, name, group):
    m = dict(m1, id=gid(), number=num, name=name, group=group)
    machines.append(m)
    return m
m3 = machine("M03", "Presse 3 (Schuler 160 t)", "Pressen")
m4 = machine("M04", "Spritzguss 1 (Arburg 470)", "Spritzguss")
m4["shortStopThreshold"] = "00:02:00"

def article(num, name, cyc):
    a = dict(articles[0], id=gid(), number=num, name=name, targetCycle=f"00:00:{cyc:02d}")
    articles.append(a)
    return a
a1 = articles[0]
a2 = article("4711-02", "Halter rechts", 12)
a3 = article("4800-05", "Lasche verzinkt", 8)
a4 = article("5200-10", "Deckel PA6 GF30", 30)

def tool(num, name, mult, life, strokes):
    t = dict(tools[0], id=gid(), number=num, name=name, multiplier=mult, toolLifeStrokes=life, strokesSinceReset=strokes)
    tools.append(t)
    return t
t1 = tools[0]
t1.update(strokesSinceReset=46200)
t2 = tool("WZ-101", "Folgeverbund Halter rechts", 2, 50000, 18400)
t3 = tool("WZ-140", "Stanzwerkzeug Lasche", 1, 120000, 61000)
t4 = tool("WZ-210", "4-fach-Form Deckel", 4, 250000, 102000)

for m in (m3, m4):
    channels.append({"id": gid(), "machineId": m["id"], "name": "Temperatur", "unit": "°C", "kind": "Process", "min": 180 if m is m3 else 255, "max": 225 if m is m3 else 285})
    channels.append({"id": gid(), "machineId": m["id"], "name": "Energie", "unit": "kWh", "kind": "EnergyCounter", "min": None, "max": None})
    plans.append({"id": gid(), "machineId": m["id"], "name": "Schmierung" if m is m3 else "Düse reinigen", "basis": "RunHours", "interval": 40 if m is m3 else 80,
                  "lastDoneAt": iso(NOW - dt.timedelta(days=2)), "warningShare": 0.9})
plans.append({"id": gid(), "machineId": m1["id"], "name": "Werkzeugwechsel prüfen", "basis": "Days", "interval": 7, "lastDoneAt": iso(NOW - dt.timedelta(days=6, hours=10)), "warningShare": 0.9})
for p in plans:
    if p["machineId"] == m1["id"] and p["name"] == "Schmierung":
        p["lastDoneAt"] = iso(NOW - dt.timedelta(days=3, hours=4))
    elif p["machineId"] == m2["id"]:
        p["lastDoneAt"] = iso(NOW - dt.timedelta(days=1, hours=6))

# Simulation
orders, events, scrapb, assigns = [], [], [], []
signals = {}
order_no = [24100]

def sig(m, t, kind, value, channel=None):
    signals.setdefault(m["id"], []).append({"machineId": m["id"], "timestamp": iso(t), "kind": kind, "value": value, "channel": channel})

profiles = {
    m1["id"]: dict(arts=[(a1, t1), (a2, t2)], short=0.10, long=1 / 140, unbooked=0.2, slow=1.04, setup=(25, 45)),
    m2["id"]: dict(arts=[(a2, t2), (a1, t1)], short=0.16, long=1 / 90, unbooked=0.45, slow=1.07, setup=(30, 60)),
    m3["id"]: dict(arts=[(a3, t3)], short=0.06, long=1 / 200, unbooked=0.15, slow=1.02, setup=(20, 35)),
    m4["id"]: dict(arts=[(a4, t4)], short=0.03, long=1 / 160, unbooked=0.1, slow=1.03, setup=(40, 70)),
}
weights = [("STO", 4), ("WKZ", 3), ("MAT", 2), ("PER", 1)]

def pick_reason():
    r = random.uniform(0, sum(w for _, w in weights))
    for c, w in weights:
        r -= w
        if r <= 0:
            return c
    return "STO"

def new_order(m, art, tool_, qty, status, due=None, seq=None):
    order_no[0] += 1
    o = {"id": gid(), "plantId": plant, "number": f"FA-{order_no[0]}", "articleId": art["id"], "machineId": m["id"], "targetQuantity": qty,
         "targetCycle": art["targetCycle"], "multiplier": tool_["multiplier"], "toolId": tool_["id"], "source": "Erp", "status": status,
         "operation": "10", "dueDate": iso(due) if due else None, "reportedGood": None, "transferredSetupParts": 0, "sequence": seq,
         "plannedSetupMinutes": 40}
    orders.append(o)
    return o

def ev(o, m, t, status, reason=None):
    events.append({"id": gid(), "orderId": o["id"], "machineId": m["id"], "timestamp": iso(t), "status": status, "userId": werker, "reasonId": reason})

def process(m, t, running, temp_off):
    base = 205 if m is not m4 else 270
    sig(m, t, "Process", round(base + temp_off + (random.gauss(0, 2.5) if running else -12 + random.gauss(0, 2)), 1), "Temperatur")

def simulate(m, end_state):
    p = profiles[m["id"]]
    t = START
    energy = 1000.0 + random.uniform(0, 500)
    next_proc = t
    running = False
    temp_off = 0.0
    def tick(until, run):
        nonlocal energy, next_proc
        while next_proc <= until:
            process(m, next_proc, run, temp_off)
            sig(m, next_proc, "Process", round(energy, 3), "Energie")
            next_proc += dt.timedelta(seconds=60)
        energy_rate = (22 if m is m4 else 15) if run else 3.5
        return energy_rate
    def stop(start, minutes, code):
        nonlocal running, energy, t
        end = start + dt.timedelta(minutes=minutes)
        sig(m, start, "Running", 0)
        running = False
        tick(end, False)
        energy += 3.5 * minutes / 60
        if code:
            assigns.append({"id": gid(), "machineId": m["id"], "start": iso(start), "end": iso(end), "reasonId": reasons[code], "userId": werker})
        t = end
    idx = 0
    sunday_done = set()
    while t < NOW:
        art, tool_ = p["arts"][idx % len(p["arts"])]
        idx += 1
        cyc = int(art["targetCycle"][-2:])
        hours = random.uniform(7, 16)
        qty = int(hours * 3600 / cyc * tool_["multiplier"] / 100) * 100
        last = False
        # Letzter Auftrag läuft gerade
        if t + dt.timedelta(hours=hours * 1.25) > NOW:
            qty = int(qty * 1.6)
            last = True
        o = new_order(m, art, tool_, qty, "Finished", due=t + dt.timedelta(hours=hours * 1.6))
        ev(o, m, t, "Setup")
        setup_min = random.uniform(*p["setup"])
        if m is m4 and last and end_state == "setup":
            o["status"] = "Setup"
            setup_min = (NOW - t).total_seconds() / 60 - 1
        stop(t, setup_min * 0.85, "RUE")
        # Anfahrteile
        sig(m, t, "Running", 1); running = True
        for _ in range(random.randint(4, 10)):
            t += dt.timedelta(seconds=cyc * 1.5)
            sig(m, t, "Stroke", 1)
        stop(t, setup_min * 0.15, "RUE")
        if o["status"] == "Setup":
            break
        ev(o, m, t, "Production")
        produced = 0
        sig(m, t, "Running", 1); running = True
        while produced < qty and t < NOW:
            # Sonntag Auftragsmangel M03/M04
            loc = t + dt.timedelta(hours=1)
            if m in (m3, m4) and loc.weekday() == 6 and loc.date() not in sunday_done and loc.hour >= 6:
                sunday_done.add(loc.date())
                end = (loc.replace(hour=6, minute=0, second=0) + dt.timedelta(days=1)) - dt.timedelta(hours=1)
                ev(o, m, t, "Interrupted", reasons["AM"])
                stop(t, (min(end, NOW) - t).total_seconds() / 60, "AM")
                ev(o, m, t, "Production")
                sig(m, t, "Running", 1); running = True
                continue
            # M02: Prozessabweichung am Vortag
            temp_off = 24 if (m is m2 and NOW - dt.timedelta(hours=30) < t < NOW - dt.timedelta(hours=29, minutes=20)) else 0
            r = random.random()
            worse = m is m2 and t > NOW - dt.timedelta(days=3)
            if r < p["long"] * (2.2 if worse else 1) * cyc / 60:
                code = None if random.random() < p["unbooked"] else ("WKZ" if worse and random.random() < 0.6 else pick_reason())
                stop(t, random.uniform(6, 45), code)
                sig(m, t, "Running", 1); running = True
                continue
            if r < (p["long"] + p["short"] / 10) * cyc / 60:
                stop(t, random.uniform(20, 55) / 60, None)
                sig(m, t, "Running", 1); running = True
                continue
            c = cyc * random.gauss(p["slow"], 0.025)
            if m is m3 and NOW - dt.timedelta(hours=5) < t < NOW - dt.timedelta(hours=4, minutes=40):
                c = cyc * 1.25  # Taktzeit außerhalb Toleranz
            t += dt.timedelta(seconds=c)
            tick(t, True)
            energy += (22 if m is m4 else 15) * c / 3600
            sig(m, t, "Stroke", 1)
            sig(m, t, "CycleTime", round(c, 2))
            produced += tool_["multiplier"]
        # Planmäßige Wartung zwischendurch bei M01
        if t >= NOW or last:
            o["status"] = "Production"
            o["dueDate"] = iso(NOW + dt.timedelta(hours=6 if m is m2 else random.uniform(16, 30)))
            if m is m2 and end_state == "stopped":
                # steht seit 25 min ohne Grund
                start = NOW - dt.timedelta(minutes=25)
                signals[m["id"]] = [s for s in signals[m["id"]] if s["timestamp"] < iso(start)]
                sig(m, start, "Running", 0)
                t2 = start
                while t2 < NOW:
                    sig(m, t2, "Process", round(193 + random.gauss(0, 1.5), 1), "Temperatur")
                    t2 += dt.timedelta(seconds=60)
            break
        ev(o, m, t, "Finished")
        n = max(1, int(produced * random.uniform(0.004, 0.02)))
        scrapb.append({"id": gid(), "orderId": o["id"], "machineId": m["id"], "timestamp": iso(t - dt.timedelta(minutes=5)), "quantity": n,
                       "reasonId": random.choice(scraps), "userId": werker})
        if random.random() < 0.3:
            stop(t, random.uniform(15, 25), "WAR")
    # Warteschlange
    for i, (late, h) in enumerate([(m is m2, 30), (False, 64)]):
        art, tool_ = p["arts"][(idx + i) % len(p["arts"])]
        new_order(m, art, tool_, int(random.uniform(3, 9)) * 1000, "Created", due=NOW + dt.timedelta(hours=h), seq=10 * (i + 1))

simulate(m1, "running")
simulate(m2, "stopped")
simulate(m3, "running")
simulate(m4, "setup")

# Aufgaben, wie sie die Überwachung erzeugt hätte
tasks = [
    {"id": gid(), "machineId": m2["id"], "createdAt": iso(NOW - dt.timedelta(hours=29, minutes=58)), "kind": "ProcessLimit",
     "title": "M02: Temperatur außerhalb der Toleranz (229.4 °C)", "details": "Grenzen 180 bis 225 °C", "state": "Open", "sourceKey": f"process-x"},
    {"id": gid(), "machineId": m3["id"], "createdAt": iso(NOW - dt.timedelta(hours=4, minutes=58)), "kind": "CycleTolerance",
     "title": "M03: Taktzeit 5 Takte außerhalb der Toleranz", "details": "Soll 8 s ± 10 %, zuletzt 10.0 s", "state": "Open", "sourceKey": "cycle-x"},
    {"id": gid(), "machineId": m1["id"], "createdAt": iso(NOW - dt.timedelta(hours=2)), "kind": "Manual",
     "title": "Abstreifer nachstellen", "details": "Grat an Kante B, Schichtleiter", "state": "Open"},
]

for m in machines:
    for s in signals.get(m["id"], []):
        pass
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

save("Machine", machines); save("Article", articles); save("Tool", tools); save("ProcessChannel", channels)
save("MaintenancePlan", plans); save("ProductionOrder", orders); save("OrderEvent", events); save("ScrapBooking", scrapb)
save("DowntimeAssignment", assigns); save("ShopfloorTask", tasks)
save("SystemSettings", [{"id": "00000000-0000-0000-0000-000000000001", "terminalLogin": {"badge": True, "password": True, "personnelNumber": True, "anonymous": True}}])
print(len(orders), "Aufträge", sum(len(v) for v in signals.values()), "Signale")
