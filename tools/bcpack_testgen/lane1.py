"""Règle de la voie 1 du BC1 (bcpack-rs PR #11) vérifiée sur le cas chiffré de l'issue #10."""
# Règle voie 1 (bcpack-rs PR #11) : vérification sur le cas de l'issue #10 (sorties de VIctory/PortVI)
POS=[0,3,1,2]   # code -> position le long de la ligne d'endpoints (codes 0,2,3,1 = positions 0..3)
COD=[0,2,3,1]   # position -> code
def add_lines(ref,res):
    out=0
    for p in range(16):
        c=COD[(POS[(ref>>(2*p))&3]+POS[(res>>(2*p))&3])&3]
        out|=c<<(2*p)
    return out
le=lambda b:int.from_bytes(bytes(b),'little')
blk0_idx=le([0x50,0x50,0xfa,0xaf])
res0=le([0xaa]*4)            # symbole de quadrant 0 partout : codes 2
got=add_lines(blk0_idx,res0)
print('indices bloc 1 =',got.to_bytes(4,'little').hex(),'attendu 0a0a5ff5 ->',got==le([0x0a,0x0a,0x5f,0xf5]))
print('référence nulle (x=0) :',res0.to_bytes(4,'little').hex(),'= aaaaaaaa attendu')
# propriétés : (res = tout code 0 = position 0) laisse la référence inchangée
import random
r=random.Random(1)
for _ in range(1000):
    a=r.getrandbits(32)
    assert add_lines(a,0)==a
print('identité sur résidu nul OK')
