"""Build the standalone ScarletNX extension without replacing the game runtime."""
import argparse, json, os, re, subprocess
from pathlib import Path
p=Path(__file__).resolve().parent
root=Path("E:/Xenoblade 3/XC3-PC")
compiler=Path(os.environ.get('MRP_CLANG','F:/snx/deps/tools/llvm-mingw-20261006-ucrt-x86_64/bin/clang.exe'))
assets=json.loads((p/'artwork.json').read_text(encoding='utf8'))
keys=['XC1','FC','XC2','TORNA','XC3','FR']
def build(out, target):
    out=out.resolve()
    out.mkdir(exist_ok=True,parents=True)
    assert len(assets)==len({a['image'] for a in assets})==6
    defs=[]
    for k,a in zip(keys,assets):
        url=a['image']
        assert len(url)<256 and re.fullmatch(r'https://(?:assets|www)\.nintendo\.com/[A-Za-z0-9_,./-]+',url)
        defs.append(f'#define ART_{k} "{url}"')
    (out/'artwork.h').write_text('\n'.join(defs)+'\n',encoding='ascii')
    args=[str(compiler),'-std=c11','-Wall','-Wextra','-Werror','-Wno-unused-function','-O2','-I'+str(out),
          '-I'+str(root/'src/snx/src/common'),'-I'+str(root/'src/snx/src/nx'),str(p/'marine.c')]
    if target=='model':
        args.extend([str(p/'model_test.c'),'-o',str(out/'model.exe')])
    else:
        name={'offline':'offline.dll','release':'presence.dll','mock':'mock.dll'}[target]
        if target=='offline':args+=['-DMARINE_OFFLINE']
        if target=='mock':args+=['-DMARINE_MOCK']
        args.extend(['-shared','-Wl,--no-insert-timestamp','-s',str(p/'xc1.c')])
        if target!='offline':args.append(str(p/'discord.c'))
        args+=['-o',str(out/name)]
    subprocess.run(args,check=True)
if __name__=='__main__':
    ap=argparse.ArgumentParser()
    ap.add_argument('out',type=Path)
    ap.add_argument('target',choices=['model','offline','release','mock'])
    a=ap.parse_args()
    build(a.out,a.target)
