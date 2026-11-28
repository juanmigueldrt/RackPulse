# Verifica: cables UTP sólo H/V, sin solapamiento colineal y con >=1 px libre entre cables paralelos.
import json,sys,itertools
d=json.load(open("RackPulse.json",encoding="utf-8"))
def walk(n,screen=None):
    nm=n.get("name","")
    if n.get("type")=="FRAME" and nm.startswith(("Dark /","Light /")): screen=nm
    if n.get("type")=="GROUP" and nm.startswith(("Cable UTP","Trazo UTP activo","Trayectoria viva")):
        yield screen,nm,[c["absoluteBoundingBox"] for c in n["children"]]
    for c in n.get("children",[]): yield from walk(c,screen)
by={}
for sc,nm,rs in walk(d["document"]): by.setdefault(sc,[]).append((nm,rs))
bad=0; tot=0
for sc,cabs in by.items():
    tot+=len(cabs)
    # trazo activo + trayectoria viva = mismo cable
    def cid(nm): return "ACTIVO" if nm.startswith(("Trazo UTP activo","Trayectoria viva")) else nm
    for (n1,r1),(n2,r2) in itertools.combinations(cabs,2):
        if cid(n1)==cid(n2): continue
        for a in r1:
            for b in r2:
                ha=a["width"]>a["height"]; hb=b["width"]>b["height"]
                if ha!=hb: continue  # cruce perpendicular permitido
                if ha:
                    ov=min(a["x"]+a["width"],b["x"]+b["width"])-max(a["x"],b["x"])
                    gap=max(a["y"],b["y"])-min(a["y"]+a["height"],b["y"]+b["height"])
                else:
                    ov=min(a["y"]+a["height"],b["y"]+b["height"])-max(a["y"],b["y"])
                    gap=max(a["x"],b["x"])-min(a["x"]+a["width"],b["x"]+b["width"])
                if ov>0.5 and gap<0.99:
                    bad+=1
                    if bad<15: print("VIOLACION",sc,"|",n1,"|",n2,"gap=%.2f ov=%.1f"%(gap,ov))
print("pantallas con cables:",len(by),"cables:",tot,"violaciones:",bad)
for sc in sorted(by): print(" ",sc,len(by[sc]))
