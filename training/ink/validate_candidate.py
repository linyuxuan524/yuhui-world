"""Stage1 exact integer still/video review, with honest source geometry labels."""
from pathlib import Path
import argparse,importlib.util,json,sys,time
sys.dont_write_bytecode=True
import numpy as np,cv2,torch
from PIL import Image
from train_wash import E,H,P,DATA,Ink,Integer,HI,sha,savej,tensor,rgb,metrics,panel,down2,up2
from balance import normalize
from quality import gray,temporal,style_stats

def freeze(args):
    checkpoint=E/args.checkpoint;out=E/args.output;out.mkdir(exist_ok=False)
    spec=importlib.util.spec_from_file_location('wash_freezer',HI/'export_integer.py');ex=importlib.util.module_from_spec(spec);spec.loader.exec_module(ex)
    ex.freeze(checkpoint,out/'export/baseline/ink/model/frozen')
    savej(out/'binding.json',dict(checkpoint=str(checkpoint),checkpoint_sha256=sha(checkpoint),stage=1,status='INTEGER_EXPORT_FOR_SOFTWARE_REVIEW_ONLY',board_tested=False,hardware_validated_new_weights=False))
    state=torch.load(checkpoint,weights_only=True);widths=tuple(int(state[n+'.0.weight'].shape[0]) for n in ('enc1','enc2','enc3'));model=Integer(out/'export');flt=Ink(widths).eval();flt.load_state_dict(state);rows=[]
    for c in json.loads((DATA/'dataset.json').read_text('utf-8'))['rows']:
        if c['split']!='review':continue
        folder=out/c['id'];folder.mkdir();q=np.load(DATA/'data'/(c['id']+'.npz'));x=q['x']
        with torch.no_grad():floating=rgb(flt(tensor(x)))
        low,_,stats=model.run(x);a=up2(low)
        native=np.array(Image.open(DATA/'data'/c['id']/'native720.png'));old=np.array(Image.open(DATA/'data'/c['id']/'old320_style.png'));before=np.array(Image.open(DATA/'data'/c['id']/'original640.png'))
        for n,z in [('output640_int8',low),('output720_int8',a),('output720_float',up2(floating))]:Image.fromarray(z).save(folder/(n+'.png'))
        panel(folder/'comparison.jpg',[old,native,before,a],['旧320 · 风格参考','认可720p','直接640','新640 · 整数模型'],width=480,subtitle='离线整数推理 · 2倍双线性重建')
        roi=c['face_roi'] or ([220,365,640,705] if c['id']=='frame' else None)
        if roi:panel(folder/'detail.jpg',[old,native,before,a],['旧320 · 风格参考','认可720p','直接640','新640 · 整数模型'],roi,width=420,subtitle='离线整数推理 · 2倍双线性重建')
        rec=dict(case=c['id'],source_transform=c['transform'],native_shape=list(native.shape),inference_shape=list(low.shape),float_vs_integer=metrics(low,floating),before_vs_native=metrics(before,native),candidate_vs_native=metrics(a,native),clipping=stats,appearance={n:style_stats(z) for n,z in [('native',native),('old320',old),('before',before),('candidate',a)]})
        if c['face_roi']:
            x0,y0,x1,y1=c['face_roi'];rec['face_vs_native']=metrics(a[y0:y1,x0:x1],native[y0:y1,x0:x1]);rec['face_before_vs_native']=metrics(before[y0:y1,x0:x1],native[y0:y1,x0:x1])
        rows.append(rec);print('STILL',c['id'],json.dumps(rec['float_vs_integer']),flush=True)
    savej(out/'still_results.json',dict(status='SOFTWARE_REVIEW_COMPLETE_VISUAL_ACCEPTANCE_PENDING',rows=rows,checkpoint_sha256=sha(checkpoint),board_tested=False))

def video(args):
    out=E/args.output;dest=out/'videos';dest.mkdir(exist_ok=False);candidate=Integer(out/'export');base=Integer(HI/'export_hd_lite_body24')
    cases=[('face_motion','教室.mp4',int(round(125*29)),90),('lab_motion','实验室2.mp4',210,90)]
    reports=[]
    for cid,name,start,count in cases:
        folder=dest/cid;folder.mkdir();cap=cv2.VideoCapture(str(P/'vedio'/name));fps=cap.get(cv2.CAP_PROP_FPS);dims=[int(cap.get(cv2.CAP_PROP_FRAME_WIDTH)),int(cap.get(cv2.CAP_PROP_FRAME_HEIGHT))];cap.set(cv2.CAP_PROP_POS_FRAMES,start)
        writer=cv2.VideoWriter(str(folder/'comparison.mp4'),cv2.VideoWriter_fourcc(*'mp4v'),fps,(1280,780));assert writer.isOpened();rows=[];prev=None;started=time.monotonic()
        for i in range(count):
            ok,b=cap.read();assert ok;source=cv2.cvtColor(b,cv2.COLOR_BGR2RGB);source,transform=normalize(source);x=down2(source)
            a,_,_=candidate.run(x);a=up2(a);before,_,_=base.run(x);before=up2(before)
            # Native reference on every consecutive frame, not an unrelated still.
            native,_,_=base.run(source);arrays=[source,native,before,a]
            rec=dict(index=start+i,timestamp_ms=cap.get(cv2.CAP_PROP_POS_MSEC),candidate_vs_native=metrics(a,native),before_vs_native=metrics(before,native))
            if prev is not None:
                cg,pg=gray(source),gray(prev[0]);back=cv2.calcOpticalFlowFarneback(cg,pg,None,.5,3,15,3,5,1.2,0);forward=cv2.calcOpticalFlowFarneback(pg,cg,None,.5,3,15,3,5,1.2,0)
                hh,ww=cg.shape;yy,xx=np.indices((hh,ww),dtype=np.float32);mx,my=xx+back[...,0],yy+back[...,1];fw=cv2.remap(forward,mx,my,cv2.INTER_LINEAR);valid=(mx>=3)&(mx<ww-3)&(my>=3)&(my<hh-3)&(np.linalg.norm(back+fw,axis=2)<1.5)
                rec['flow_valid_fraction']=float(valid.mean());rec['flow_residual_mae']={n:temporal(pa,ca,back,valid) for n,pa,ca in zip(['source','native','before','candidate'],prev,arrays)}
                rec['gradient_energy']={n:float((np.abs(np.diff(gray(z).astype(np.float32),axis=0)).mean()+np.abs(np.diff(gray(z).astype(np.float32),axis=1)).mean())/2) for n,z in zip(['source','native','before','candidate'],arrays)}
            canvas=np.full((780,1280,3),255,np.uint8)
            for j,(z,label) in enumerate(zip(arrays,['SOURCE NORMALIZED','ACCEPTED NATIVE720','BEFORE HALF640','CANDIDATE HALF640'])):
                y0,x0=30+(j//2)*390,(j%2)*640;canvas[y0:y0+360,x0:x0+640]=cv2.resize(z,(640,360))
                cv2.putText(canvas,label,(x0+8,y0-4),cv2.FONT_HERSHEY_SIMPLEX,.45,(0,0,0),1,cv2.LINE_AA)
            writer.write(cv2.cvtColor(canvas,cv2.COLOR_RGB2BGR));prev=arrays;rows.append(rec)
            if i in (0,count//2,count-1):
                for n,z in zip(['source','native','before','candidate'],arrays):Image.fromarray(z).save(folder/f'{i:03d}_{n}.png')
            if i%15==0:print('VIDEO',cid,i,'seconds',round(time.monotonic()-started,1),flush=True)
        writer.release();cap.release();check=cv2.VideoCapture(str(folder/'comparison.mp4'));decoded=0
        while True:
            ok,_=check.read()
            if not ok:break
            decoded+=1
        check.release();assert decoded==count
        report=dict(id=cid,source=str(P/'vedio'/name),source_sha256=sha(P/'vedio'/name),decoded_dimensions=dims,normalization=transform,normalized_dimensions=[1280,720],inference_dimensions=[640,360],output_dimensions=[1280,720],fps_metadata=fps,first_frame=start,consecutive_frames=count,duration_seconds=count/fps,preview_decoded_frames=decoded,preview_geometry='full frames at preserved16:9 aspect ratio in2x2 layout; selected full resolution frames saved separately',rows=rows)
        report['mean_flow_residual']={n:float(np.mean([q['flow_residual_mae'][n] for q in rows if 'flow_residual_mae'in q])) for n in ['source','native','before','candidate']};savej(folder/'result.json',report);reports.append({k:v for k,v in report.items() if k!='rows'});savej(dest/'summary.json',dict(status='DEVELOPMENT_CLIPS_COMPLETE_NOT_LONG_RUN_VALIDATION',clips=reports,board_tested=False,warning='Lower flow error can result from lost texture; inspect visual texture and gradient energy together.'))
    print('VIDEOS_COMPLETE',flush=True)

if __name__=='__main__':
    ap=argparse.ArgumentParser();ap.add_argument('action',choices=['freeze','video']);ap.add_argument('--checkpoint',default='wash_v1/model.pt');ap.add_argument('--output',default='selected_review');a=ap.parse_args();torch.set_num_threads(4);{'freeze':freeze,'video':video}[a.action](a)
