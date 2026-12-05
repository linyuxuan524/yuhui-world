"""Bind new brush weights to exact integer evidence and isolated RTL fixtures."""
from pathlib import Path
import argparse,importlib.util,json,re,shutil,struct,sys
import numpy as np,torch
from PIL import Image
from teacher_probe import E,H,W,DATA,tensor,up2,down2,savej,sha
from train_wash import Ink,Integer,Critic,ink_view,SOURCE,SHA,OLD,OLD_SHA
import validate_candidate as validation
validation.E=E
PRIOR=H/'half360_validation_20261025_2155'

def audit(args):
    run=E/args.checkpoint;state=torch.load(run,weights_only=True);model=Ink((12,24,24)).eval();model.load_state_dict(state);layers=[];hooks=[]
    def hook(name):
        def fn(m,x,y):layers.append(dict(name=name,shape=list(y.shape),MAC=int(y.numel()*m.in_channels//m.groups*m.kernel_size[0]*m.kernel_size[1])))
        return fn
    for n,m in model.named_modules():
        if isinstance(m,torch.nn.Conv2d):hooks.append(m.register_forward_hook(hook(n)))
    with torch.no_grad():model(torch.zeros(1,3,360,640))
    for h in hooks:h.remove()
    q=np.load(E/'paint_data/s0_002.npz');p=model(tensor(q['x']));d=Critic().eval();cs=torch.load(run.parent/'training_only_critics.pt',weights_only=True);d.load_state_dict({k[2:]:v for k,v in cs.items() if k.startswith('1.')})
    for param in d.parameters():param.requires_grad_(False)
    from brush_train import style_neutral
    loss=-d(style_neutral(ink_view(p[:,:,60:124,80:144]))).mean();g=torch.autograd.grad(loss,model.enc2[0].weight)[0];assert torch.isfinite(g).all() and g.abs().sum()>0
    assert sha(SOURCE)==SHA and sha(OLD)==OLD_SHA
    plan=json.loads((E/args.output/'export/baseline/ink/model/frozen/plan.json').read_text())
    savej(E/args.output/'model_audit.json',dict(checkpoint_sha256=sha(run),parameters=sum(p.numel() for p in model.parameters()),FP32_parameter_bytes=sum(p.numel()*p.element_size() for p in model.parameters()),integer_parameter_bytes=plan['parameter_bytes'],widths=[12,24,24],ordinary_MAC=sum(r['MAC'] for r in layers),folded_head_MAC=sum(r['MAC'] for r in layers)-layers[-1]['MAC']+360*640*3*12*4,ink_critic_gradient_abs_sum=float(g.abs().sum()),accepted_checkpoints_unchanged=True,layer_MAC=layers,board_tested=False,training_source_sha256=sha(run.parent/'training_source.py')))

def hx(raw):
    assert len(raw)%16==0
    return ''.join(raw[i:i+16][::-1].hex()+'\n' for i in range(0,len(raw),16))

def c8(a):
    h,w,c=a.shape;b=np.zeros(((c+7)//8,h,w,8),np.int8)
    for k in range(c):b[k//8,:,:,k%8]=a[:,:,k]
    return b.tobytes()

def rtl_prepare(args):
    out=E/args.output;export=out/'export';sim=out/'rtl640';sim.mkdir(exist_ok=False)
    cp=W/'person2/ink_full720_20261024/runtime_compiler.py';spec=importlib.util.spec_from_file_location('brush_compiler',cp);compiler=importlib.util.module_from_spec(spec);spec.loader.exec_module(compiler);compiler.ROOT=export
    files,layout=compiler.compile_runtime(640,360,True)
    d=layout['descriptors'][1]['words'];d[32]=0;d[33]=640*360*4;d[37]=640*4;d[39]|=256|2048
    head=layout['descriptors'][-1];d=head['words'];d[12]|=1024|2048;d[6]=d[26]=640*360*4;head['output_bytes']=d[6];d[14]=d[15]=2;d[18]=d[19]=0;d[35]=180;d[36]=320;d[39]&=~512
    raw=b''.join(struct.pack('<64I',*d['words']) for d in layout['descriptors']);files['microcode.bin']=raw
    assert raw==(PRIOR/'integer640/segments/ink_program.bin').read_bytes(),'Same graph/dimensions expected; certificate reuse otherwise invalid'
    seg=export/'segments';seg.mkdir()
    for n,b in files.items():(seg/('ink_'+('program.bin' if n=='microcode.bin' else n))).write_bytes(b)
    layout.update(inference_dimensions=[640,360],reconstruction_dimensions=[1280,720],direct_rgbx_input=True,direct_rgbx_output=True,polyphase_head=True,postprocess=0,status='NUMERICAL_FIXTURE_ONLY_NOT_LOADABLE_BOARD_PACKAGE')
    savej(export/'runtime_layout.json',layout)
    source=np.array(Image.open(DATA/'data/board_face/source720.png').convert('RGB'));x=down2(source);capture={};model=Integer(export);y,_,_=model.run(x,capture)
    assert np.array_equal(y,np.array(Image.open(out/'board_face/output640_int8.png')))
    golden=export/'golden';golden.mkdir();np.savez_compressed(golden/'tensors_nhwc_int8.npz',**capture)
    inp=np.zeros((360,640,4),np.uint8);inp[...,:3]=x;inp[...,3]=np.arange(640,dtype=np.uint16)[None,:]%256;result=np.zeros_like(inp);result[...,:3]=y
    (golden/'input640.rgbx').write_bytes(inp.tobytes());(golden/'output640.rgbx').write_bytes(result.tobytes())
    initial=[]
    for n,addr in [('weights',0xc00000),('biases',0xc20000),('parameters',0xc30000),('program',0xc40000)]:initial.append('@%x\n'%(addr//16)+hx((seg/('ink_'+n+'.bin')).read_bytes()))
    initial.append('@%x\n'%(layout['input_tensor_offset']//16)+hx(c8(capture['input'])));initial.append('@d0000\n'+hx(inp.tobytes()));(sim/'init.hex').write_text(''.join(initial))
    checks=[]
    for d in layout['descriptors']:
        n=d['name'];b=b'' if d['virtual'] else c8(capture[n]);offset=d['output_offset']//16
        if n=='head':b=result.tobytes();offset=0x1100000//16
        (sim/f'expected_{d["operation"]}.hex').write_text(hx(b));checks.append(f'{d["operation"]} {offset} {len(b)//16}\n')
    (sim/'checks.txt').write_text(''.join(checks))
    # The output head trained this round: regenerate, then independently decode
    # all 2,048 ROM lanes; never reuse the old accepted head constants.
    frozen=export/'baseline/ink/model/frozen';plan=json.loads((frozen/'plan.json').read_text());op=next(o for o in plan['operations'] if o['name']=='head');r=op['weight'];w=np.frombuffer((frozen/'parameters.bin').read_bytes(),r['dtype'],count=int(np.prod(r['shape'])),offset=r['offset']).reshape(r['shape']).astype(np.int32);assert w.shape==(3,3,3,12)
    folded=np.zeros((4,3,2,2,12),np.int32)
    for py in range(2):
        for px in range(2):
            for ky in range(3):
                for kx in range(3):folded[py*2+px,:,(py+ky-1)//2+1-py,(px+kx-1)//2+1-px,:]+=w[:,ky,kx,:]
    assert folded.min()>=-512 and folded.max()<=511
    words=[]
    for phase in range(4):
        for ky in range(2):
            for kx in range(2):
                for block in range(2):
                    word=0
                    for co in range(3):
                        for lane in range(8):
                            ch=block*8+lane;v=int(folded[phase,co,ky,kx,ch]) if ch<12 else 0;word|=(v&1023)<<(10*(co*8+lane))
                    words.append(word)
    prior_engine=PRIOR/'numerical_kernel/rtl/tri_operation_engine.sv';s=prior_engine.read_text();s,n=re.subn(r"coefficients\[(\d+)\]=640'h[0-9a-f]+",lambda m:f"coefficients[{m[1]}]=640'h{words[int(m[1])]:0160x}",s);assert n==32
    engine=sim/'tri_operation_engine.sv';engine.write_text(s)
    decoded={int(i):int(v,16) for i,v in re.findall(r"coefficients\[(\d+)\]=640'h([0-9a-f]+)",s)}
    for idx,word in decoded.items():
        for co in range(8):
            for lane in range(8):
                v=(word>>(10*(co*8+lane)))&1023;v=v-1024 if v&512 else v;ch=(idx%2)*8+lane
                assert v==(int(folded[idx//8,co,(idx%8)//4,(idx%4)//2,ch]) if co<3 and ch<12 else 0)
    shutil.copy2(PRIOR/'rtl640/tb.sv',sim/'tb.sv');sources=[]
    for p in map(Path,json.loads((PRIOR/'rtl640/sources.json').read_text())):
        sources.append(engine if p.name=='tri_operation_engine.sv' else sim/'tb.sv' if p.name=='tb.sv' else p)
    savej(sim/'sources.json',[str(p) for p in sources]);savej(sim/'source_hashes.json',{str(p):sha(p) for p in sources})
    savej(out/'rtl_preparation.json',dict(checkpoint_sha256=plan['checkpoint_sha256'],integer_parameters_sha256=sha(frozen/'parameters.bin'),program_identical_to_prior640=True,head_rom_rebuilt=True,head_rom_lanes_checked=2048,operations=len(layout['descriptors']),new_coefficients_sha256=sha(engine),compiler_sha256=sha(cp),board_tested=False))

def rtl_run(args):
    sys.path.insert(0,str(PRIOR));import run_rtl
    run_rtl.E=E/args.output;run_rtl.main()

if __name__=='__main__':
    p=argparse.ArgumentParser();p.add_argument('action',choices=['freeze','video','audit','rtl_prepare','rtl_run']);p.add_argument('--checkpoint',default='brush_v1/model.pt');p.add_argument('--output',default='brush_v1_review');args=p.parse_args();torch.set_num_threads(4)
    if args.action in ('freeze','video'):getattr(validation,args.action)(args)
    else:globals()[args.action](args)
