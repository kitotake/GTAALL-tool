"""Miroir Python (structure identique) du décodeur C# BcPackBc1.DecodeSymbols ; sert à vérifier la logique sans compilateur.
Lancer : python3 tools/bcpack_testgen/mirror.py (compare aux vecteurs de bcpack-rs et au décodeur de référence)."""
import json, hashlib
import os, sys
_HERE = os.path.dirname(os.path.abspath(__file__))
_RS = os.path.join(_HERE, "..", "..", "sous-tool", "bcpack-rs", "python")
sys.path.insert(0, _HERE); sys.path.insert(0, _RS)
from bcpack_tables import BASE_TABLE, FREQ_TABLE, RF_TABLE, RS_TABLE, RN_TABLE
import bcpack as ref
flat=lambda t:[v for e in t for q in e for v in q]
Base,Freq,Rf,Rs,Rn=map(flat,(BASE_TABLE,FREQ_TABLE,RF_TABLE,RS_TABLE,RN_TABLE))
L=1<<24
AB=[7,7,4,5,4,4,5,4,7,7,7,7]; EW=[5,6,5,5,6,5]
class Lane: pass
def Inverse(mb,eab,cf):
    nseg=eab+2; seg=0
    for k in range(nseg-1,0,-1):
        if cf>=Base[mb+k]: seg=k;break
    baseX=0 if seg==0 else 1<<(seg-1)
    dist=((cf-Base[mb+seg])+Rn[mb+seg])&0xFFFF
    prod=dist*Rf[mb+seg]
    steps=(((prod&0xFFFFFFFF)>>15)>>Rs[mb+seg])&0x1FF
    return (baseX+steps)&0x1FF
def Fwd(ln,x,sym):
    mb=ln.MB
    seg=0 if sym==0 else sym.bit_length()
    st=0 if seg==0 else 1<<(seg-1)
    fa=Freq[mb+seg]
    cfa=(Base[mb+seg]+fa*(sym-st))&0xFFFF
    if cfa==0: f=(fa-1)&0xFFFF;cf=1
    else: f=fa;cf=cfa
    return (f*(x>>16)+(x&0xFFFF)-cf)&0xFFFFFFFF
IDLE,H0,H1,H2,PROC,DRAIN=range(6)
def need(ln):
    if ln.IbFull: return False
    if ln.State in (H0,H1,H2): return True
    return ln.State==PROC and ln.InRem>0
def decode_symbols(data,blocks):
    lanes=[]
    for i in range(12):
        l=Lane(); l.Idx=i;l.Ab=AB[i];l.Target=blocks;l.State=IDLE;l.Ib=0;l.IbFull=False;l.Sym=0;l.SymFull=False
        l.InRem=l.OutRem=0;l.P0=l.P1=0;l.Hdr3=l.Flush=False;l.Q=l.Eab=0;l.Done=False;l.Go=True;l.Stall=False
        l.Syms=[0]*blocks;l.SymCount=0;l.Final=0;l.MB=0;lanes.append(l)
    slots=[False]*12;pos=0;end=len(data);cycle=0
    maxc=64*(blocks*12+len(data))+1000
    lastChange=0;lp=ls=lst=-1
    while cycle<maxc:
        served=0
        for ln in lanes:
            symReady=not slots[ln.Idx]; blockedOut=ln.SymFull and not symReady
            nd=need(ln); req=nd and not blockedOut; valid=False;b=0
            if req and served<8 and pos<end: b=data[pos];valid=True
            ln.Stall=(nd and not valid) or blockedOut
            if ln.Stall: continue
            if ln.State in (PROC,DRAIN): ln.P0=Fwd(ln,ln.P1,ln.Sym) if ln.SymFull else ln.P1
            if valid: ln.Ib=b;pos+=1;served+=1;ln.IbFull=True
            if ln.SymFull:
                slots[ln.Idx]=True
                if ln.SymCount<len(ln.Syms): ln.Syms[ln.SymCount]=ln.Sym
                ln.SymCount+=1; ln.SymFull=False
        for ln in lanes:
            if ln.Stall: continue
            st=ln.State
            if st==IDLE:
                if ln.Go: ln.Go=False;ln.State=H0;ln.OutRem=ln.Target;ln.P0=ln.P1=0
            elif st==H0:
                if ln.IbFull:
                    b=ln.Ib;ln.IbFull=False;ln.InRem=0;ln.State=H1;ln.Q=b&15;ln.Hdr3=(b&0x20)!=0;ln.Flush=(b&0x10)!=0
                    e=ln.Ab-(b>>6)
                    if e<0: e&=15
                    ln.Eab=e if e<10 else 9
                    if ln.Eab>8: raise Exception('eab')
                    ln.MB=(ln.Eab*16+ln.Q)*10
            elif st==H1:
                if ln.IbFull:
                    ln.IbFull=False
                    if ln.Hdr3: ln.InRem=ln.Ib;ln.State=H2
                    else: ln.InRem=ln.Ib+1;ln.State=PROC
            elif st==H2:
                if ln.IbFull:
                    ln.IbFull=False;ln.InRem=((ln.Ib<<8)|(ln.InRem&0xFF))+257;ln.State=PROC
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
                        else:
                            ln.Done=True;ln.State=IDLE;ln.Final=Fwd(ln,x,ln.Sym) if nsf else x
                elif x<=L:
                    if newOut>0:
                        ln.State=H0
                        if ln.Flush: ln.P0=0;ln.P1=0
                    else:
                        ln.Done=True;ln.State=IDLE;ln.Final=Fwd(ln,x,ln.Sym) if nsf else x
        anySlot=False;allActive=True
        for i in range(12):
            if slots[i]: anySlot=True
            inactive=lanes[i].Done and not lanes[i].SymFull and not slots[i]
            if not inactive and not slots[i]: allActive=False
        if anySlot and allActive: slots=[False]*12
        cycle+=1
        if all(l.Done and not l.SymFull for l in lanes):
            for i in range(12):
                f=lanes[i].Final
                if f not in (L,L>>8,L>>16): raise Exception('illegal')
                if lanes[i].SymCount!=blocks: raise Exception('count')
            return [l.Syms for l in lanes],pos
        st_=sum(l.SymCount for l in lanes);sts=sum(l.State for l in lanes)
        if pos!=lp or st_!=ls or sts!=lst: lp,ls,lst=pos,st_,sts;lastChange=cycle
        elif cycle-lastChange>64: raise Exception('noprog')
    raise Exception('limit')
if __name__=='__main__':
    import glob,os
    vd=os.path.join(_RS,'..','tests','vectors')+os.sep
    for fn in sorted(os.listdir(vd)):
        v=json.load(open(vd+fn)); chunk=bytes.fromhex(v['chunk_hex'])
        syms,c=decode_symbols(chunk,v['blocks'])
        r=ref.decode_lanes(chunk,ref.BC1_ALPHABET_BITS,[v['blocks']]*12)
        print(fn,'mirror==expected',syms==v['symbols'],'consumed',c,r['consumed'],'== ref',syms==r['syms'] and c==r['consumed'])
    # truncated / random
    import random
    v=json.load(open(vd+'synthetic_11.json'));chunk=bytes.fromhex(v['chunk_hex'])
    for name,d in [('trunc',chunk[:40]),('rand',bytes(random.Random(7).randrange(256) for _ in range(600)))]:
        try: decode_symbols(d,64);print(name,'DECODED?!')
        except Exception as e: print(name,'refused:',e)
