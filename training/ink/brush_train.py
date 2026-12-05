"""Paint-teacher distillation with real brush crops; unchanged deployable graph.

All denoising, gamma adjustment, masks and critics are TRAINING ONLY.
The deployed student takes ordinary RGB640 and has no painting/image compositor.
"""
from pathlib import Path
import argparse,json,random,sys,time,copy
import numpy as np,cv2,torch
from torch import nn
import torch.nn.functional as F
from PIL import Image
from teacher_probe import E,H,W,DATA,load_teacher,infer,tensor,rgb,up2,down2,panel,savej,sha
from train_wash import Ink,Style,Critic,ink_view,patches,distribution,gradients,weighted,chroma,SOURCE,SHA,OLD,OLD_SHA

REFINED=W/'work/ink_unified_20261010_2320/wide_decoder/unified_teacher_600.pt'
HORSE=Path('C:/Users/32474/AppData/Local/Temp/codex-clipboard-d3171a94-c736-499e-941a-b226702ce50e.png')

def clean_teacher_input(x):
    a=cv2.bilateralFilter(x,9,32,7)
    return np.uint8((a.astype(np.float32)/255)**.78*255+.5)

def prepare():
    out=E/'paint_data';out.mkdir(exist_ok=False)
    teacher,_,_=load_teacher();teacher.load_state_dict(torch.load(REFINED,weights_only=True))
    hd=Ink((12,24,24)).eval();hd.load_state_dict(torch.load(SOURCE,weights_only=True))
    records=[];inputs=[]
    for c in json.loads((DATA/'dataset.json').read_text('utf-8'))['rows']:
        if c['split']!='train':continue
        q=np.load(DATA/'data'/(c['id']+'.npz'))
        inputs.append(dict(id=c['id'],x=q['x'],native=q['native'],mask=q['mask'],source=c['path'],transform=c['transform']))
    frontal=json.loads((W/'work/ink_art_alignment_20261010_1755/curated_scale/additional_sources.json').read_text('utf-8'))
    for c in frontal:
        cap=cv2.VideoCapture(str(W/c['source']));cap.set(cv2.CAP_PROP_POS_MSEC,c['time_s']*1000);ok,bgr=cap.read();cap.release();assert ok
        a=cv2.cvtColor(bgr,cv2.COLOR_BGR2RGB);y=170 if c['id']<4 else 210
        crop=a[y:y+480];small=cv2.resize(crop,(315,360),interpolation=cv2.INTER_AREA);x=cv2.copyMakeBorder(small,0,0,162,163,cv2.BORDER_REPLICATE)
        mask=np.zeros((360,640),np.float32);mask[12:344,173:466]=1;mask=cv2.GaussianBlur(mask,(33,33),8)
        with torch.inference_mode():native=down2(rgb(hd(tensor(up2(x)))))
        inputs.append(dict(id=f'front_{c["id"]:02d}',x=x,native=native,mask=mask,source=c['source'],time_s=c['time_s'],transform=f'portrait420x960 crop y{y}:{y+480}, resize315x360, replicate side padding; training augmentation, not native720'))
    for item in inputs:
        gains=[1.,.65,1.20] if item['mask'].sum()>0 else [1.]
        for gain in gains:
            name=item['id']+(f'_g{gain:.2f}' if gain!=1 else '')
            x=np.uint8(np.clip(item['x'].astype(np.float32)*gain,0,255)+.5)
            target=infer(teacher,clean_teacher_input(x))
            # Exposure augmentation shares the geometry anchor, not another photograph target.
            np.savez_compressed(out/(name+'.npz'),x=x,target=target,native=item['native'],mask=item['mask'])
            if gain==1:
                panel(out/(name+'.jpg'),[x,target,item['native']],['原输入','笔墨教师目标','五官结构参考'],width=400,subtitle='训练样本 · 不是验证结果')
            records.append({k:v for k,v in item.items() if k not in ('x','native','mask')}|dict(id=name,gain=gain,sha256=sha(out/(name+'.npz')),has_face=bool(item['mask'].sum()>0)))
            print('PAINT_DATA',name,flush=True)
    refout=E/'real_brush_crops';refout.mkdir(exist_ok=False);a=np.array(Image.open(HORSE).convert('RGB'))
    # No full horse, lettering, seal, border or camera icon is sampled.
    boxes=[(330,270,640,530),(240,60,500,290),(650,45,920,290),(140,400,345,690)]
    refs=[]
    for i,box in enumerate(boxes):
        x0,y0,x1,y1=box;p=refout/f'horse_brush_{i}.png';Image.fromarray(a[y0:y1,x0:x1]).save(p);refs.append(dict(path=str(p),source_sha256=sha(HORSE),crop_xyxy=box,kind='user brush reference'))
    for i,(filename,box) in enumerate([('reference_03.png',(250,180,1750,950)),('reference_10.png',(80,220,1750,950))]):
        a=np.array(Image.open(DATA/filename).convert('RGB'));x0,y0,x1,y1=box;p=refout/f'video_wash_{i}.png';Image.fromarray(a[y0:y1,x0:x1]).save(p);refs.append(dict(path=str(p),source_sha256=sha(DATA/filename),crop_xyxy=box,kind='user muted-color ink video'))
    savej(E/'paint_manifest.json',dict(rows=records,real_style_crops=refs,teacher_path=str(REFINED),teacher_sha256=sha(REFINED),teacher_preprocessing='bilateral d9 sigmaColor32 sigmaSpace7; gamma0.78; training only',review_ids=['board_face','frame','ceiling','lab_room','face_125'],scope='same subjects/environments; disjoint development frames, not an independent test set'))

def grams_loss(a,b):return sum((x-y).abs().mean()/(y.abs().mean()+.03) for x,y in zip(a,b))/len(a)

def style_neutral(x):
    # Patch critic judges pigment variation without enforcing the horse paper color.
    return (x-x.mean((2,3),keepdim=True)+.65).clamp(0,1)

def train(args):
    torch.manual_seed(261044);rng=random.Random(261044);out=E/args.run;out.mkdir(exist_ok=False)
    manifest=json.loads((E/'paint_manifest.json').read_text('utf-8'));style=Style().eval();items=[]
    for rec in manifest['rows']:
        q=np.load(E/'paint_data'/(rec['id']+'.npz'));item={k:tensor(q[k]) for k in ('x','target','native')};item['mask']=torch.from_numpy(q['mask'].copy())[None,None];item['id']=rec['id']
        with torch.no_grad():
            item['wash']=ink_view(item['target']);item['grams']=[s.detach() for s in style(F.interpolate(item['target'],size=(180,320),mode='bilinear',align_corners=False))]
        items.append(item)
    refs=[]
    for r in manifest['real_style_crops']:
        a=np.array(Image.open(r['path']).convert('RGB'));t=tensor(cv2.resize(a,(256,256),interpolation=cv2.INTER_AREA));refs.append(t)
    faces=[q for q in items if q['mask'].sum()>0];bgs=[q for q in items if q['mask'].sum()==0]
    model=Ink((12,24,24)).eval();model.load_state_dict(torch.load(SOURCE,weights_only=True));critics=nn.ModuleList([Critic(),Critic()])
    opt=torch.optim.Adam(model.parameters(),lr=7e-5,betas=(.5,.99));od=torch.optim.Adam(critics.parameters(),lr=5e-5,betas=(.5,.99))
    contract=dict(status='RUNNING_NOT_ACCEPTED',stage=1,steps_budget=args.steps,wall_seconds_budget=1500,initial_sha256=SHA,graph='Ink(12,24,24), unchanged operators; all layers including head may train',batchnorm='fixed running stats, affine trainable',real_painting_patch_critics=True,teacher_preprocessing_at_inference=False,face_mask_at_inference=False,inference='raw RGB640x360 -> single CNN -> integer bilinear1280x720',training_manifest_sha256=sha(E/'paint_manifest.json'),not_full_ChipGAN=True,deadline_local='2026-10-26T02:00:00+08:00')
    savej(out/'contract.json',contract);history=[];start=time.monotonic()
    for step in range(1,args.steps+1):
        q=rng.choice(faces if step%2 else bgs);x,t,n,m=[q[k] for k in ('x','target','native','mask')];bg=1-m;p=model(x)
        paired=weighted((p-t).abs(),bg)+.85*weighted((p-t).abs(),m)
        # Keep broad facial layout and actual eye/mouth edges, allow tonal ink washes.
        face=weighted((F.avg_pool2d(p,4)-F.avg_pool2d(n,4)).abs(),F.avg_pool2d(m,4))
        gp,gn=gradients(p),gradients(n);edge=sum(weighted((a-b).abs(),z) for a,b,z in zip(gp,gn,[m[:,:,1:],m[:,:,:,1:]]))
        wash=ink_view(p);washloss=F.l1_loss(F.avg_pool2d(wash,4),F.avg_pool2d(q['wash'],4))
        sp=style(F.interpolate(p,size=(180,320),mode='bilinear',align_corners=False));gram=grams_loss(sp,q['grams'])
        color=F.l1_loss(F.avg_pool2d(chroma(p),12),F.avg_pool2d(chroma(t),12))
        # Real local brush crops, not previous student outputs, define adversarial style.
        ref=rng.choice(refs);real=patches(ref,torch.zeros_like(ref[:,:1]),rng,4,64)
        fake=patches(p,m,rng,4,64);realpatch=[style_neutral(real),style_neutral(ink_view(real))];fakepatch=[style_neutral(fake),style_neutral(ink_view(fake))]
        for z in critics.parameters():z.requires_grad_(True)
        dl=sum(F.relu(1-d(r)).mean()+F.relu(1+d(f.detach())).mean() for d,r,f in zip(critics,realpatch,fakepatch))/2
        od.zero_grad();dl.backward();od.step()
        for z in critics.parameters():z.requires_grad_(False)
        adv=-sum(d(f).mean() for d,f in zip(critics,fakepatch))/2
        ramp=min(1.,max(0.,(step-300)/700));loss=3.*paired+.65*face+.65*edge+.65*washloss+.32*gram+.55*color+.018*ramp*adv
        eq=p.new_tensor(0.)
        if step%8==0:
            shifted=F.pad(x[:,:,:-2,:-2],(2,0,2,0),mode='reflect');ps=model(shifted);eq=F.l1_loss(ps[:,:,10:-8,10:-8],p.detach()[:,:,8:-10,8:-10]);loss+=.35*eq
        loss+=.5*(F.relu(-p).mean()+F.relu(p-1).mean());assert torch.isfinite(loss)
        opt.zero_grad();loss.backward();nn.utils.clip_grad_norm_(model.parameters(),1.);opt.step()
        if step==int(args.steps*.7):
            for g in opt.param_groups:g['lr']*=.4
        if step==1 or step%100==0:
            r=dict(step=step,seconds=time.monotonic()-start,total=float(loss.detach()),paired=float(paired.detach()),face=float(face.detach()),face_edge=float(edge.detach()),wash=float(washloss.detach()),gram=float(gram.detach()),adversarial=float(adv.detach()),discriminator=float(dl.detach()),equivariance=float(eq.detach()));history.append(r);savej(out/'history.json',history);print(json.dumps(r),flush=True)
        if step in (500,1000,2000,4000,args.steps):torch.save(model.state_dict(),out/f'step_{step:04d}.pt')
        if time.monotonic()-start>1500:break
    torch.save(model.state_dict(),out/'model.pt');torch.save(critics.state_dict(),out/'training_only_critics.pt');contract.update(status='FLOAT_TRAINED_REVIEW_PENDING',steps_completed=step,elapsed_seconds=time.monotonic()-start,checkpoint_sha256=sha(out/'model.pt'));savej(out/'contract.json',contract)
    (out/'training_source.py').write_bytes(Path(__file__).read_bytes());assert sha(SOURCE)==SHA and sha(OLD)==OLD_SHA

def review(args):
    import train_wash
    train_wash.E=E
    train_wash.review(argparse.Namespace(run=args.run,review_dir=args.review_dir))

if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('action',choices=['prepare','train','review']);p.add_argument('--run',default='brush_v1');p.add_argument('--steps',type=int,default=6000);p.add_argument('--review-dir',default='float_review');args=p.parse_args();torch.set_num_threads(4)
    if args.action=='prepare':prepare()
    elif args.action=='train':train(args)
    else:review(args)
