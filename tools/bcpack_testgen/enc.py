"""Encodeur rANS de test (miroir de bcpack-rs/src/encode.rs) + entrelacement des 12 voies, pour fabriquer des flux BC1 valides
(voie 1 nulle ou non nulle). Les flux produits sont relus à l'identique par le décodeur de référence de bcpack-rs.
Lancer : python3 tools/bcpack_testgen/enc.py"""
# Encodeur rANS de test (miroir de bcpack-rs/src/encode.rs) + entrelacement par rejeu de l'alimentation, pour fabriquer des flux BC1 valides.
import random, hashlib, json
import os, sys
_HERE = os.path.dirname(os.path.abspath(__file__))
_RS = os.path.join(_HERE, "..", "..", "sous-tool", "bcpack-rs", "python")
sys.path.insert(0, _HERE); sys.path.insert(0, _RS)
import mirror as M
from mirror import *
def lane_bytes(ab, syms, q=7):
    eab=ab; mb=(eab*16+q)*10
    class Fake: pass
    ln=Fake(); ln.MB=mb
    x=L; rev=[]
    for s in reversed(syms):
        seg=0 if s==0 else s.bit_length()
        st=0 if seg==0 else 1<<(seg-1)
        fa=Freq[mb+seg]; cfa=(Base[mb+seg]+fa*(s-st))&0xFFFF
        f,c=((fa-1)&0xFFFF,1) if cfa==0 else (fa,cfa)
        while x>=(f<<16): rev.append(x&0xFF); x>>=8
        x=((x//f)<<16)+(x%f)+c
        assert L<=x<(1<<32)
    for sh in (0,8,16,24): rev.append((x>>sh)&0xFF)
    payload=bytes(reversed(rev))
    n=len(payload)
    if n<=256: hdr=bytes([q, n-1])            # z=0, hdr3=0, flush=0
    else: hdr=bytes([0x20|q, (n-257)&0xFF, (n-257)>>8])
    return hdr+payload
def interleave(lane_streams, blocks):
    """Rejoue le décodeur avec une file d'octets par voie ; l'ordre de service donne le flux partagé."""
    queues=[list(b) for b in lane_streams]; out=bytearray()
    class Src:
        def __getitem__(self,_): raise
    # copie du décodeur avec source par voie
    lanes=[]
    for i in range(12):
        l=Lane(); l.Idx=i;l.Ab=AB[i];l.Target=blocks;l.State=IDLE;l.Ib=0;l.IbFull=False;l.Sym=0;l.SymFull=False
        l.InRem=l.OutRem=0;l.P0=l.P1=0;l.Hdr3=l.Flush=False;l.Q=l.Eab=0;l.Done=False;l.Go=True;l.Stall=False
        l.Syms=[0]*blocks;l.SymCount=0;l.Final=0;l.MB=0;lanes.append(l)
    slots=[False]*12;cycle=0;lastchg=0;prev=None
    while cycle<10**7:
        served=0
        for ln in lanes:
            symReady=not slots[ln.Idx]; blocked=ln.SymFull and not symReady
            nd=need(ln); req=nd and not blocked; valid=False;b=0
            if req and served<8 and queues[ln.Idx]: b=queues[ln.Idx].pop(0);valid=True;out.append(b)
            ln.Stall=(nd and not valid) or blocked
            if ln.Stall: continue
            if ln.State in (PROC,DRAIN): ln.P0=Fwd(ln,ln.P1,ln.Sym) if ln.SymFull else ln.P1
            if valid: ln.Ib=b;served+=1;ln.IbFull=True
            if ln.SymFull:
                slots[ln.Idx]=True; ln.Syms[ln.SymCount]=ln.Sym; ln.SymCount+=1; ln.SymFull=False
        for ln in lanes:
            if ln.Stall: continue
            st=ln.State
            if st==IDLE:
                if ln.Go: ln.Go=False;ln.State=H0;ln.OutRem=ln.Target;ln.P0=ln.P1=0
            elif st==H0:
                if ln.IbFull:
                    b=ln.Ib;ln.IbFull=False;ln.InRem=0;ln.State=H1;ln.Q=b&15;ln.Hdr3=(b&0x20)!=0;ln.Flush=(b&0x10)!=0
                    e=ln.Ab-(b>>6)
                    if e<0:e&=15
                    ln.Eab=e if e<10 else 9; ln.MB=(ln.Eab*16+ln.Q)*10
            elif st==H1:
                if ln.IbFull:
                    ln.IbFull=False
                    if ln.Hdr3: ln.InRem=ln.Ib;ln.State=H2
                    else: ln.InRem=ln.Ib+1;ln.State=PROC
            elif st==H2:
                if ln.IbFull: ln.IbFull=False;ln.InRem=((ln.Ib<<8)|(ln.InRem&0xFF))+257;ln.State=PROC
            else:
                will=st==PROC and ln.P0<L and ln.InRem>0 and ln.IbFull
                x=(((ln.P0&0xFFFFFF)<<8)|ln.Ib) if will else ln.P0
                nsf=x>L and ln.OutRem>0
                newOut=ln.OutRem-1 if nsf else ln.OutRem
                ln.P1=x;ln.OutRem=newOut
                if nsf: ln.Sym=Inverse(ln.MB,ln.Eab,x&0xFFFF)
                ln.SymFull=nsf
                if st==PROC:
                    if will: ln.InRem-=1;ln.IbFull=False
                    if ln.InRem==0:
                        if newOut>0:
                            if x==L:
                                ln.State=H0
                                if ln.Flush: ln.P1=0
                            else: ln.State=DRAIN
                        else: ln.Done=True;ln.State=IDLE;ln.Final=Fwd(ln,x,ln.Sym) if nsf else x
                elif x<=L:
                    if newOut>0:
                        ln.State=H0
                        if ln.Flush: ln.P0=0;ln.P1=0
                    else: ln.Done=True;ln.State=IDLE;ln.Final=Fwd(ln,x,ln.Sym) if nsf else x
        any_=any(slots); allact=all((slots[i] or (lanes[i].Done and not lanes[i].SymFull)) for i in range(12))
        if any_ and allact: slots=[False]*12
        cycle+=1
        if all(l.Done and not l.SymFull for l in lanes):
            assert all(not q for q in queues),'octets non consommés'
            return bytes(out),[l.Syms for l in lanes]
        st_=sum(l.SymCount for l in lanes)+sum(l.State for l in lanes)+len(out)
        if st_!=prev: prev=st_;lastchg=cycle
        elif cycle-lastchg>200: raise Exception('blocage')
    raise Exception('limite')
def make(n,seed,lane1_mode):
    r=random.Random(seed); S=[[0]*n for _ in range(12)]
    for i in range(n):
        d=0 if (i<3 or r.random()<0.3) else r.randint(1,min(i,40))
        S[0][i]=2*d                        # distance en arrière d (unzigzag positif), lane1 = 0 => d_endpoint = d
        if lane1_mode=='zero': S[1][i]=0
        else:
            x=0 if i<2 or r.random()<0.4 else r.randint(1,min(i,30)); S[1][i]=x
            # d_endpoint = x + unz(v0) ; on garde d_endpoint<=i : v0 = zigzag de (d - x)
            dd=d; delta=dd-x; S[0][i]=(2*delta) if delta>=0 else (2*(-delta)-1)
        for l in range(2,8): S[l][i]=r.randint(0,(1<<(AB[l]+1))-1)
        for l in range(8,12): S[l][i]=r.randint(0,255)
    return S
if __name__=='__main__':
    for mode,seed in (('zero',11),('index',12)):
        n=48; S=make(n,seed,mode)
        ls=[lane_bytes(AB[l],S[l]) for l in range(12)]
        stream,dsyms=interleave(ls,n)
        assert dsyms==S,'décodage miroir différent des symboles encodés'
        st2,used=decode_symbols(stream+bytes(3),n)
        assert st2==S and used==len(stream)
        print(mode,'octets',len(stream),'round-trip OK')
