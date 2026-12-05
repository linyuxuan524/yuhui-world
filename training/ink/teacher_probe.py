"""Show true ChipGAN brush abstraction before another lightweight distillation.

Offline author-checkpoint teacher only. Never label these pictures board output.
"""
from pathlib import Path
import ast,hashlib,json,sys,time
sys.dont_write_bytecode=True
import numpy as np,cv2,torch
from torch import nn
from PIL import Image
E=Path(__file__).resolve().parent;H=E.parent;P=H.parent;W=P.parent
sys.path.insert(0,str(H/'wash_recovery_20261026_0005'))
from train_wash import DATA,down2,up2,panel,savej,sha,tensor,rgb

def load_teacher():
    src=W/'work/ink_feasibility_20261010_0906/probe_chipgan.py';tree=ast.parse(src.read_text('utf-8'))
    definitions=ast.Module(body=[n for n in tree.body if isinstance(n,ast.ClassDef) and n.name in ('Residual','Generator')],type_ignores=[])
    env={'nn':nn,'torch':torch};exec(compile(definitions,str(src),'exec'),env);m=env['Generator']().eval()
    path=W/'work/ink_feasibility_20261010_0906/chipgan_source/latest_net_G_A.pth';state=torch.load(path,weights_only=True,map_location='cpu');omitted=[k for k in state if k.endswith(('running_mean','running_var'))]
    for k in omitted:del state[k]
    m.load_state_dict(state,strict=True);return m,path,omitted

def infer(m,a):
    with torch.inference_mode():z=m(tensor(a)*2-1)
    return np.uint8(np.clip((z[0].permute(1,2,0).numpy()+1)*127.5,0,255)+.5)

def main():
    torch.set_num_threads(4);out=E/'teacher_review';out.mkdir(exist_ok=False);m,path,omitted=load_teacher();rows=[]
    for c in json.loads((DATA/'dataset.json').read_text('utf-8'))['rows']:
        if c['split']!='review':continue
        dest=out/c['id'];dest.mkdir();q=np.load(DATA/'data'/(c['id']+'.npz'));x=q['x'];source=np.array(Image.open(DATA/'data'/c['id']/'source720.png'));native=np.array(Image.open(DATA/'data'/c['id']/'native720.png'));t=time.monotonic();a=infer(m,x);b=infer(m,cv2.resize(x,(320,180),interpolation=cv2.INTER_AREA)) if False else None
        #256/320 teacher geometry requires divisible4;180 is valid, but only640
        #is used here so all scenes have the same scale and no padding difference.
        Image.fromarray(a).save(dest/'teacher640.png');large=up2(a);Image.fromarray(large).save(dest/'teacher720.png')
        panel(dest/'comparison.jpg',[source,native,large],['输入画面','此前认可720p','论文原教师 · 风格研究'],width=520,subtitle='研究教师浮点预览 · 不是新训练模型/板端结果')
        roi=c['face_roi'] or ([220,365,640,705] if c['id']=='frame' else None)
        if roi:panel(dest/'detail.jpg',[source,native,large],['输入画面','此前认可720p','论文原教师 · 风格研究'],roi,width=420,subtitle='研究教师浮点预览 · 不是新训练模型/板端结果')
        rows.append(dict(id=c['id'],seconds=time.monotonic()-t,shape=list(a.shape)));print('TEACHER_REVIEW',c['id'],round(rows[-1]['seconds'],2),flush=True)
    savej(out/'result.json',dict(status='AUTHOR_CHECKPOINT_STYLE_PROBE_ONLY',checkpoint=str(path),sha256=sha(path),normalization='InstanceNorm current image statistics',omitted_legacy_running_buffers=omitted,rows=rows,not_trained_here=True,board_candidate=False,parameters=sum(p.numel() for p in m.parameters())))

if __name__=='__main__':main()
