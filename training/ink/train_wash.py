"""Bounded stage-1 recovery. Training-only RGB ink critics and region supervision.

Adaptation of ChipGAN's erosion/blur discrimination, not a full reproduction.
No HED, cycle-GAN, segmentation, discriminator or image blend in deployment.
"""
from pathlib import Path
import argparse,copy,hashlib,importlib.util,json,random,sys,time,datetime
sys.dont_write_bytecode=True
import numpy as np
import cv2
from PIL import Image,ImageDraw,ImageFont
import torch
from torch import nn
import torch.nn.functional as F
E=Path(__file__).resolve().parent;H=E.parent;P=H.parent
DATA=H/'half360_stylebalance_20261025_2220'
sys.path.insert(0,str(DATA))
from balance import Ink,Style,Integer,down2,up2,metrics,sha,savej,tensor,rgb,weighted,gradients,SOURCE,SHA,OLD,OLD_SHA,HI

def luma(x):return .299*x[:,:1]+.587*x[:,1:2]+.114*x[:,2:3]
def chroma(x):return x-luma(x)
def blur(x,sigma=1.2):
    k=int(2*round(3*sigma)+1);u=torch.arange(k,device=x.device,dtype=x.dtype)-k//2
    g=torch.exp(-u*u/(2*sigma*sigma));g=g/g.sum();w=(g[:,None]*g[None,:])[None,None].expand(x.shape[1],1,k,k)
    return F.conv2d(F.pad(x,(k//2,)*4,mode='reflect'),w,groups=x.shape[1])
def ink_view(x):return blur(-F.max_pool2d(-F.pad(x,(2,)*4,mode='replicate'),5,1),1.2)

class Critic(nn.Module):
    def __init__(self):
        super().__init__();layers=[];ci=3
        for co in (12,24,32):
            layers += [nn.utils.spectral_norm(nn.Conv2d(ci,co,3,2,1)),nn.LeakyReLU(.2)];ci=co
        layers += [nn.utils.spectral_norm(nn.Conv2d(ci,1,3,1,1))];self.layers=nn.Sequential(*layers)
    def forward(self,x):return self.layers(x*2-1)

def patches(x,mask,rng,count=5,size=64):
    h,w=x.shape[-2:];out=[]
    for _ in range(count):
        for attempt in range(25):
            y=rng.randrange(8,h-size-7);z=rng.randrange(8,w-size-7)
            if float(mask[:,:,y:y+size,z:z+size].mean())<.05:break
        out.append(x[:,:,y:y+size,z:z+size])
    return torch.cat(out)

def distribution(a,b):
    # Local pooled statistics sorted within each channel: allow stroke placement
    # freedom instead of averaging two teachers at the same pixel.
    vals=[]
    for k in (4,12,24):
        aa=F.avg_pool2d(a,k,k).flatten(2).sort(dim=2).values
        bb=F.avg_pool2d(b,k,k).flatten(2).sort(dim=2).values
        vals.append(F.l1_loss(aa,bb))
    return sum(vals)/len(vals)

def prep():
    assert sha(SOURCE)==SHA and sha(OLD)==OLD_SHA
    rows=json.loads((DATA/'dataset.json').read_text('utf-8'))['rows']
    train=[];style=Style().eval()
    for r in rows:
        if r['split']!='train':continue
        q=np.load(DATA/'data'/(r['id']+'.npz'))
        item={k:tensor(q[k]) for k in ('x','native','legacy')};item['mask']=torch.from_numpy(q['mask'].copy())[None,None];item['id']=r['id']
        with torch.no_grad():
            item['legacy_wash']=ink_view(item['legacy'])
            item['grams']=[s.detach() for s in style(F.interpolate(item['legacy']*(1-item['mask'])+item['native']*item['mask'],size=(180,320),mode='bilinear',align_corners=False))]
        train.append(item)
    refs=[]
    for filename,box in [('reference_03.png',(250,180,1750,950)),('reference_10.png',(80,220,1750,950))]:
        a=np.array(Image.open(DATA/filename).convert('RGB'));x0,y0,x1,y1=box;a=a[y0:y1,x0:x1]
        # RGB statistics preserve muted color; exclude watermarks and end-player UI.
        with torch.no_grad():refs.append([v.detach() for v in style(F.interpolate(tensor(a),size=(180,320),mode='bilinear',align_corners=False))])
    return train,style,refs

def train(args):
    torch.manual_seed(261005);rng=random.Random(261005)
    out=E/args.run;out.mkdir(exist_ok=False)
    train,style,refs=prep();faces=[q for q in train if q['mask'].sum()>0];bgs=[q for q in train if q['mask'].sum()==0]
    model=Ink((12,24,24)).eval();model.load_state_dict(torch.load(SOURCE,weights_only=True));base=copy.deepcopy(model)
    # Preserve the already validated folded head; other generator layers may adapt.
    for p in model.head.parameters():p.requires_grad_(False)
    critics=nn.ModuleList([Critic(),Critic()]);opt=torch.optim.Adam([p for p in model.parameters() if p.requires_grad],lr=4e-5,betas=(.5,.99));od=torch.optim.Adam(critics.parameters(),lr=8e-5,betas=(.5,.99))
    contract=dict(status='RUNNING_NOT_ACCEPTED',stage=1,initial_checkpoint=str(SOURCE),initial_sha256=SHA,steps_budget=args.steps,wall_seconds_budget=1800,deadline_local='2026-10-26T02:00:00+08:00',widths=[12,24,24],frozen_modules=['head'],batchnorm='eval running statistics fixed; affine trainable',rgb_style=True,mixed_pixel_targets=False,training_only_critics=['RGB patch','RGB erosion5_gaussian1.2 patch'],training_only_face_masks=True,inference_extra_modules=False,full_ChipGAN_reproduction=False,HED=False,cycle_consistency=False,reference_video_sha256=json.loads((DATA/'reference_probe.json').read_text('utf-8'))['sha256'],data_manifest=str(DATA/'dataset.json'),train_ids=[q['id'] for q in train],review_ids=[r['id'] for r in json.loads((DATA/'dataset.json').read_text('utf-8'))['rows'] if r['split']=='review'],critic_weight=args.adv,legacy_pixel_weight=args.legacy,face_pixel_weight=3.0,face_gradient_weight=1.1,temporal='two-pixel translation equivariance every8 steps; actual video checked separately',scope='same environments and subjects; heldout frames are development, not independent generalization')
    savej(out/'contract.json',contract);hist=[];start=time.monotonic();saved=[]
    for step in range(1,args.steps+1):
        q=rng.choice(faces if step%2 else bgs);x,native,old,mask=[q[k] for k in ('x','native','legacy','mask')];bg=1-mask;p=model(x)
        # Exact paired teacher for background wash; HD geometry only for faces.
        bgpix=weighted((p-old).abs(),bg)
        face=weighted((p-native).abs(),mask)
        gp,gn=gradients(p),gradients(native)
        faceedge=weighted((gp[0]-gn[0]).abs(),mask[:,:,1:])+weighted((gp[1]-gn[1]).abs(),mask[:,:,:,1:])
        # Preserve large-scale scene arrangement without pinning every brush edge.
        structure=weighted((F.avg_pool2d(p,24)-F.avg_pool2d(native,24)).abs(),F.avg_pool2d(bg,24))
        color=weighted((F.avg_pool2d(chroma(p),12)-F.avg_pool2d(chroma(native),12)).abs(),F.avg_pool2d(bg,12))
        wash=ink_view(p);washloss=distribution(wash*bg+native*mask,q['legacy_wash']*bg+native*mask)
        sp=style(F.interpolate(p*bg+native*mask,size=(180,320),mode='bilinear',align_corners=False))
        gram=sum((a-b).abs().mean()/(b.abs().mean()+.03) for a,b in zip(sp,q['grams']))/len(sp)
        reference=sum(sum((a-b).abs().mean()/(b.abs().mean()+.03) for a,b in zip(sp,ref))/len(sp) for ref in refs)/len(refs)
        fakepatch=[patches(p,mask,rng),patches(wash,mask,rng)]
        realpatch=[patches(old,mask,rng),patches(q['legacy_wash'],mask,rng)]
        for z in critics.parameters():z.requires_grad_(True)
        dloss=sum(F.relu(1-d(r)).mean()+F.relu(1+d(f.detach())).mean() for d,r,f in zip(critics,realpatch,fakepatch))/2
        od.zero_grad();dloss.backward();od.step()
        for z in critics.parameters():z.requires_grad_(False)
        adv=-sum(d(f).mean() for d,f in zip(critics,fakepatch))/2
        ramp=min(1.,max(0.,(step-100)/400))
        loss=args.legacy*bgpix+3.*face+1.1*faceedge+.18*structure+.65*color+.65*washloss+.22*gram+.018*reference+args.adv*ramp*adv
        equiv=p.new_tensor(0.)
        if step%8==0:
            shifted=F.pad(x[:,:,:-2,:-2],(2,0,2,0),mode='reflect');ps=model(shifted)
            equiv=F.l1_loss(ps[:,:,10:-8,10:-8],p.detach()[:,:,8:-10,8:-10]);loss+=.25*equiv
        loss+=.5*(F.relu(-p).mean()+F.relu(p-1).mean())
        assert torch.isfinite(loss)
        opt.zero_grad();loss.backward();nn.utils.clip_grad_norm_(model.parameters(),1.);opt.step()
        if step==int(args.steps*.75):
            for g in opt.param_groups:g['lr']*=.4
        if step==1 or step%100==0:
            rec=dict(step=step,seconds=time.monotonic()-start,total=float(loss.detach()),background=float(bgpix.detach()),face=float(face.detach()),face_edge=float(faceedge.detach()),wash=float(washloss.detach()),style=float(gram.detach()),color=float(color.detach()),adversarial=float(adv.detach()),discriminator=float(dloss.detach()),equivariance=float(equiv.detach()))
            hist.append(rec);savej(out/'history.json',hist);print(json.dumps(rec),flush=True)
        if step in (500,1000,2000,args.steps):
            name=f'step_{step:04d}.pt';torch.save(model.state_dict(),out/name);saved.append(name)
        if time.monotonic()-start>1800:break
    torch.save(model.state_dict(),out/'model.pt');torch.save(critics.state_dict(),out/'training_only_critics.pt')
    assert all(torch.equal(v,base.head.state_dict()[k]) for k,v in model.head.state_dict().items())
    contract.update(status='FLOAT_TRAINED_REVIEW_PENDING',steps_completed=step,elapsed_seconds=time.monotonic()-start,saved=saved,checkpoint_sha256=sha(out/'model.pt'),head_unchanged=True)
    savej(out/'contract.json',contract);assert sha(SOURCE)==SHA and sha(OLD)==OLD_SHA

def panel(path,arrays,labels,roi=None,width=450,subtitle='浮点检查点 · 尚未验收'):
    ims=[Image.fromarray(a).crop(roi) if roi else Image.fromarray(a) for a in arrays];height=round(ims[0].height*width/ims[0].width)
    canvas=Image.new('RGB',(len(ims)*width,height+55),'white');draw=ImageDraw.Draw(canvas);font=ImageFont.truetype('C:/Windows/Fonts/msyh.ttc',17)
    for i,(im,label) in enumerate(zip(ims,labels)):
        draw.text((i*width+5,2),label,font=font,fill='black');draw.text((i*width+5,27),subtitle,font=font,fill='#777777');canvas.paste(im.resize((width,height),Image.Resampling.LANCZOS),(i*width,55))
    canvas.save(path,quality=96)

def review(args):
    run=E/args.run;out=run/args.review_dir;out.mkdir(exist_ok=False);rows=[]
    paths=[run/f'step_{n:04d}.pt' for n in (500,1000,2000) if (run/f'step_{n:04d}.pt').exists()]
    if (run/'model.pt').exists():paths.append(run/'model.pt')
    assert paths
    models=[]
    for path in paths:
        state=torch.load(path,weights_only=True);widths=tuple(int(state[n+'.0.weight'].shape[0]) for n in ('enc1','enc2','enc3'));m=Ink(widths).eval();m.load_state_dict(state);models.append(m)
    for c in json.loads((DATA/'dataset.json').read_text('utf-8'))['rows']:
        if c['split']!='review':continue
        dest=out/c['id'];dest.mkdir();q=np.load(DATA/'data'/(c['id']+'.npz'));native=np.array(Image.open(DATA/'data'/c['id']/'native720.png'));old=np.array(Image.open(DATA/'data'/c['id']/'old320_style.png'));before=np.array(Image.open(DATA/'data'/c['id']/'original640.png'));outputs=[]
        for m,path in zip(models,paths):
            with torch.no_grad():a=up2(rgb(m(tensor(q['x']))))
            Image.fromarray(a).save(dest/(path.stem+'.png'));outputs.append(a)
            rec=dict(case=c['id'],checkpoint=path.name,vs_native=metrics(a,native))
            if c['face_roi']:
                x0,y0,x1,y1=c['face_roi'];rec['face_vs_native']=metrics(a[y0:y1,x0:x1],native[y0:y1,x0:x1])
            rows.append(rec)
        panel(dest/'progress.jpg',[old,native]+outputs,['旧320风格','认可720p']+[p.stem for p in paths],width=330)
        panel(dest/'comparison.jpg',[old,native,before,outputs[-1]],['旧320风格','认可720p','直接640','本轮640'],width=480)
        roi=c['face_roi'] or ([220,365,640,705] if c['id']=='frame' else None)
        if roi:panel(dest/'detail.jpg',[old,native,before,outputs[-1]],['旧320风格','认可720p','直接640','本轮640'],roi=roi,width=420)
    savej(out/'metrics.json',rows);print('FLOAT_REVIEW_COMPLETE',flush=True)

if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('action',choices=['train','review']);p.add_argument('--run',default='wash_v1');p.add_argument('--steps',type=int,default=3000);p.add_argument('--adv',type=float,default=.035);p.add_argument('--legacy',type=float,default=.65);p.add_argument('--review-dir',default='float_review');a=p.parse_args();torch.set_num_threads(4)
    {'train':train,'review':review}[a.action](a)
