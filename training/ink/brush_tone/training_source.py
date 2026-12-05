"""Preserve muted background colors without copying photographic edge texture.

Low-frequency Lab reference is TRAINING TARGET CONSTRUCTION ONLY. Deployment
remains the same single RGB CNN. Face targets retain the preceding ink teacher.
"""
import json,random,time,shutil
from pathlib import Path
import numpy as np,cv2,torch
from torch import nn
import torch.nn.functional as F
from brush_train import E,Ink,weighted,chroma,gradients,tensor,rgb,panel,savej,sha,SOURCE,SHA,OLD,OLD_SHA

def paint_tone(x,t,mask):
    a=cv2.cvtColor(x.astype(np.float32)/255,cv2.COLOR_RGB2LAB);a=cv2.GaussianBlur(a,(0,0),8)
    b=cv2.cvtColor(t.astype(np.float32)/255,cv2.COLOR_RGB2LAB);bg=1-mask
    ab=.2*b[:,:,1:]+.8*(.6*a[:,:,1:]+np.array([1.,1.5],np.float32))
    c=np.linalg.norm(ab,axis=2,keepdims=True);ab*=np.minimum(1,18/np.maximum(c,1e-6))
    pigment=np.clip((np.linalg.norm(a[:,:,1:],axis=2)-5)/12,0,1)
    light=b[:,:,0]-bg*pigment*np.clip((b[:,:,0]-a[:,:,0])*.20,0,8)
    z=np.concatenate([light[:,:,None],b[:,:,1:]*mask[:,:,None]+ab*bg[:,:,None]],axis=2).astype(np.float32)
    return np.uint8(np.clip(cv2.cvtColor(z,cv2.COLOR_LAB2RGB),0,1)*255+.5)

def main():
    torch.set_num_threads(4);torch.manual_seed(261128);rng=random.Random(261128);out=E/'brush_tone';out.mkdir(exist_ok=False);data=out/'targets';data.mkdir();items=[]
    manifest=json.loads((E/'broad_paint_manifest.json').read_text())
    for rec in manifest['rows']:
        q=np.load(E/'broad_paint_data'/(rec['id']+'.npz'));x,t,m=[q[k] for k in ('x','target','mask')];target=paint_tone(x,t,m)
        item=dict(id=rec['id'],x=tensor(x),target=tensor(target),mask=torch.from_numpy(m.copy())[None,None]);items.append(item)
        np.savez_compressed(data/(rec['id']+'.npz'),target=target)
        if rec['id'] in ('s0_008','s2_015','s2_070','face_123'):panel(data/(rec['id']+'.jpg'),[x,t,target],['输入色调','前一笔墨目标','淡彩与层次目标'],width=420,subtitle='训练目标 · 非模型结果')
    faces=[q for q in items if q['mask'].sum()>0];bgs=[q for q in items if q['mask'].sum()==0];initial=E/'brush_broad/model.pt';model=Ink((12,24,24)).eval();model.load_state_dict(torch.load(initial,weights_only=True));opt=torch.optim.Adam(model.parameters(),lr=3e-5);history=[];start=time.monotonic();steps=1500
    contract=dict(status='RUNNING_NOT_ACCEPTED',stage=1,initial_sha256=sha(initial),steps_budget=steps,reason='User explicitly requires background tone and muted color as well as portraits.',target_color='Gaussian sigma8 source Lab chroma at60%, mixed80% with20% teacher chroma; maxLab chroma18; background only',target_tone='At most8 L* darker in chromatic background masses, based on smoothed source; no source edge injection',inference_extra_processing=False,graph_unchanged=True,critic_used_in_this_pass=False,parent_critic_retained_for_provenance=True,training_manifest_sha256=sha(E/'broad_paint_manifest.json'))
    savej(out/'contract.json',contract)
    for step in range(1,steps+1):
        q=rng.choice(faces if step%2 else bgs);x,t,m=[q[k] for k in ('x','target','mask')];bg=1-m;xn=(x+torch.randn_like(x)*rng.uniform(0,.035)).clamp(0,1);p=model(xn)
        pix=weighted((p-t).abs(),bg)+weighted((p-t).abs(),m)
        color=weighted((F.avg_pool2d(chroma(p),12)-F.avg_pool2d(chroma(t),12)).abs(),F.avg_pool2d(bg,12))
        gp,gt=gradients(p),gradients(t);edge=sum(F.l1_loss(a,b) for a,b in zip(gp,gt));loss=3*pix+6*color+.6*edge
        if step%8==0:
            with torch.no_grad():clean=model(x)
            loss+=.4*F.l1_loss(p,clean)
        loss+=.5*(F.relu(-p).mean()+F.relu(p-1).mean());assert torch.isfinite(loss);opt.zero_grad();loss.backward();nn.utils.clip_grad_norm_(model.parameters(),1.);opt.step()
        if step==1000:
            for g in opt.param_groups:g['lr']*=.4
        if step==1 or step%100==0:
            r=dict(step=step,seconds=time.monotonic()-start,total=float(loss.detach()),pixel=float(pix.detach()),background_color=float(color.detach()));history.append(r);savej(out/'history.json',history);print(json.dumps(r),flush=True)
    torch.save(model.state_dict(),out/'model.pt');shutil.copy2(initial.parent/'training_only_critics.pt',out/'training_only_critics.pt');(out/'training_source.py').write_bytes(Path(__file__).read_bytes());contract.update(status='FLOAT_TRAINED_REVIEW_PENDING',steps_completed=steps,seconds=time.monotonic()-start,checkpoint_sha256=sha(out/'model.pt'));savej(out/'contract.json',contract);assert sha(SOURCE)==SHA and sha(OLD)==OLD_SHA

if __name__=='__main__':main()
