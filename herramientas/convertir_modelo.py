"""Convierte los pesos oficiales de Apollo (JusperLee/Apollo, CC BY-SA 4.0) a ONNX: onda entra, onda sale.

Salen 4 piezas que se ejecutan en cadena: entra, 6 veces (bandas, tiempo) con los pesos de cada capa (capaN.pesos, 16 bits), y sale.
No es por el tamaño del archivo:
- Si la tarjeta gráfica pasa más de 2 segundos en un solo encargo, Windows cree que se ha colgado y la reinicia. Con la red entera pasaba
  en portátiles con batería.
- Cada pieza abierta reserva su propia memoria en la tarjeta. Con un archivo por capa no cabía en 4 GB.

Solo hace falta si se cambia el modelo. El resultado ya está en terceros/modelo.

  pip install torch numpy omegaconf huggingface_hub onnx
  git clone https://github.com/JusperLee/Apollo.git apollo
  (bajar pytorch_model.bin de https://huggingface.co/JusperLee/Apollo)
  python convertir_modelo.py apollo pytorch_model.bin CARPETA [segundos=4]

Si cambian los segundos, cambiar también Block en src/Core/Rebuilder.cs.
"""
import sys,os,io,contextlib,typing,collections,numpy as np,torch,torch.nn as nn,torch.nn.functional as F,omegaconf,onnx
from omegaconf import base,nodes
from onnx import numpy_helper,helper,TensorProto
REPO,PESOS,CARPETA=sys.argv[1:4]; sys.path.insert(0,REPO)
with contextlib.redirect_stdout(io.StringIO()):
    from look2hear.models.apollo import Apollo
    M=Apollo(sr=44100,win=20,feature_dim=256,layer=6)
torch.serialization.add_safe_globals([omegaconf.dictconfig.DictConfig,omegaconf.listconfig.ListConfig,base.ContainerMetadata,base.Metadata,nodes.AnyNode,typing.Any,collections.defaultdict,dict,int,list,torch.torch_version.TorchVersion])
M.load_state_dict(torch.load(PESOS,map_location="cpu",weights_only=True)["state_dict"]); M.eval().requires_grad_(False)
W,H,NB,D=882,441,80,256; K=W//2+1
SEC=int(sys.argv[4]) if len(sys.argv)>4 else 4; N=SEC*44100//H*H
class Net(nn.Module):
    def __init__(s):
        super().__init__(); w=np.hanning(W+1)[:-1]; t=np.arange(W); k=np.arange(K)[:,None]; a=2*np.pi*k*t/W
        s.register_buffer("an",torch.tensor(np.concatenate([np.cos(a)*w,-np.sin(a)*w])[:,None],dtype=torch.float32))
        c=np.full((K,1),2.0); c[0]=c[-1]=1
        s.register_buffer("sy",torch.tensor(np.concatenate([np.cos(a)*w*c/W,-np.sin(a)*w*c/W])[:,None],dtype=torch.float32))
        n=1+N//H; e=np.zeros(W+(n-1)*H)
        for i in range(n): e[i*H:i*H+W]+=w*w
        s.register_buffer("env",torch.tensor(1/np.maximum(e[H:H+N],1e-8),dtype=torch.float32)); s.T=n
        # Las 79 primeras bandas miden lo mismo: se calculan juntas con convoluciones agrupadas.
        g=79; b=M.BN; o=M.output
        s.register_buffer("bw",torch.stack([b[i][0].weight for i in range(g)])[None,:,:,None]); s.bc=nn.Conv1d(11*g,D*g,1,groups=g); s.oc=nn.Conv1d(D*g,20*g,1,groups=g)
        s.register_buffer("ow",torch.stack([o[i][0].weight for i in range(g)])[None,:,:,None])
        with torch.no_grad():
            s.bc.weight.copy_(torch.cat([b[i][1].weight for i in range(g)])); s.bc.bias.copy_(torch.cat([b[i][1].bias for i in range(g)]))
            s.oc.weight.copy_(torch.cat([o[i][1].weight for i in range(g)])); s.oc.bias.copy_(torch.cat([o[i][1].bias for i in range(g)]))
        s.lb=M.BN[79]; s.lo=M.output[79]; r=M.net[0].band_net
        s.register_buffer("cos",r.cos_freq[:NB].clone()); s.register_buffer("sin",r.sin_freq[:NB].clone())
    @staticmethod
    def rms(x,w,dim): return x*torch.rsqrt(x.pow(2).mean(dim,keepdim=True)+1e-5)*w
    def rot(s,x):
        a=x.reshape(-1,8,NB,16,2); n=torch.stack([-a[...,1],a[...,0]],-1).reshape(-1,8,NB,32); return x*s.cos+n*s.sin
    def ro(s,r,x):                                   # x: lote, 256, 80
        q=r.weight(s.rms(x,r.input_norm.weight[None,:,None],1)).reshape(-1,8,96,NB).transpose(2,3); Q,Kk,V=q.split(32,-1)
        a=(s.rot(Q)@s.rot(Kk).transpose(2,3))*(32**-0.5); y=(a.softmax(-1)@V).transpose(2,3).reshape(-1,D,NB); y=r.output(y)+x
        m=r.MLP; z=F.silu(m[1](s.rms(y,m[0].weight[None,:,None],1))); g,z=z.split(D*4,1); return y+r.MLP_output(F.silu(g)*z)
    def entra(s,x):                                  # x: 1, N
        B,T=1,s.T; X=F.conv1d(F.pad(x[:,None],(H,H),mode="reflect"),s.an,stride=H); R,I=X[:,:K],X[:,K:]
        r,i=R[:,:395].reshape(B,79,5,T),I[:,:395].reshape(B,79,5,T); e=torch.finfo(torch.float32).eps
        p=(r.pow(2).sum(2,keepdim=True)+i.pow(2).sum(2,keepdim=True)+e).sqrt(); f=torch.cat([r/p,i/p,p.log()],2)
        a=s.bc(s.rms(f,s.bw,2).reshape(B,79*11,T)).reshape(B,79,D,T)
        r,i=R[:,395:],I[:,395:]; p=(r.pow(2).sum(1,keepdim=True)+i.pow(2).sum(1,keepdim=True)+e).sqrt(); f=torch.cat([r/p,i/p,p.log()],1)
        return torch.cat([a,s.lb[1](s.rms(f,s.lb[0].weight[None,:,None],1))[:,None]],1)   # B, 80, 256, T
    def bandas(s,l,h): return s.ro(l.band_net,h.permute(0,3,2,1).reshape(s.T,D,NB)).reshape(1,s.T,D,NB).permute(0,3,2,1)
    def tiempo(s,l,h):
        y=h.reshape(NB,D,s.T)
        for c in l.seq_net.blocks:
            q=c.conv; y=y+q[4](F.silu(q[2](s.rms(q[0](y),q[1].weight[None,:,None],1))))
        return y.reshape(1,NB,D,s.T)
    def sale(s,h):
        B,T=1,s.T
        o=s.oc(s.rms(h[:,:79],s.ow,2).reshape(B,79*D,T)).reshape(B,79,20,T); o=o[:,:,:10]*torch.sigmoid(o[:,:,10:])
        q=s.lo[1](s.rms(h[:,79],s.lo[0].weight[None,:,None],1)); q=q[:,:94]*torch.sigmoid(q[:,94:])
        Y=torch.cat([o[:,:,:5].reshape(B,395,T),q[:,:47],o[:,:,5:].reshape(B,395,T),q[:,47:]],1)
        # Vuelta a onda. Las ventanas se solapan a la mitad: basta sumar mitades (ConvTranspose bloquea DirectML).
        Z=F.conv1d(Y,s.sy[:,0].T[:,:,None]); return (Z[:,:H,1:]+Z[:,H:,:-1]).transpose(1,2).reshape(1,N)*s.env
class Etapa(nn.Module):
    def __init__(s,net,f): super().__init__(); s.net=net; s.f=f
    def forward(s,h): return s.f(h)
def exporta(f,x):
    """Devuelve el modelo con todos sus números en la lista de pesos (PyTorch reparte algunos por el grafo)."""
    b=io.BytesIO(); torch.onnx.export(Etapa(net,f).eval(),(x,),b,input_names=["entrada"],output_names=["salida"],opset_version=17,dynamo=False); m=onnx.load_from_string(b.getvalue()); resto=[]
    for n in m.graph.node:
        if n.op_type=="Constant" and n.attribute[0].name=="value": c=m.graph.initializer.add(); c.CopyFrom(n.attribute[0].t); c.name=n.output[0]
        else: resto.append(n)
    del m.graph.node[:]; m.graph.node.extend(resto); return m
def guarda(m,nombre):
    m.doc_string="Apollo (Kai Li, Yi Luo), github.com/JusperLee/Apollo, CC BY-SA 4.0. Convertido a ONNX con pesos de 16 bits para DJ Audio Check."
    onnx.checker.check_model(m); onnx.save(m,f"{CARPETA}/{nombre}.onnx")
def extremo(f,x,nombre):
    """Principio o final de la red: pesos dentro, guardados en 16 bits y calculados en 32 (la mitad de tamaño sin diferencia audible)."""
    m=exporta(f,x); g=m.graph; new=[]
    for t in list(g.initializer):
        v=numpy_helper.to_array(t)
        if v.dtype!=np.float32 or v.size<2000 or 2*K in v.shape or v.size==N: continue      # lo pequeño y la transformada necesitan toda la precisión
        g.initializer.remove(t); g.initializer.append(numpy_helper.from_array(v.astype(np.float16),t.name+"_16")); new.append(helper.make_node("Cast",[t.name+"_16"],[t.name],to=TensorProto.FLOAT))
    resto=list(g.node); del g.node[:]; g.node.extend(new+resto); guarda(m,nombre)
def capa(fs,x,nombre):
    """Las 6 capas son iguales salvo los pesos: un solo grafo con los pesos como entradas p00, p01... Devuelve los de cada capa, en ese orden."""
    ms=[exporta(f,x) for f in fs]; ini=[list(m.graph.initializer) for m in ms]; g=ms[0].graph; pesos=[[] for _ in fs]; nombres={}
    assert all([n.op_type for n in m.graph.node]==[n.op_type for n in g.node] for m in ms) and len({len(i) for i in ini})==1
    for k,t in enumerate(ini[0]):
        v=[numpy_helper.to_array(i[k]) for i in ini]; assert len({a.shape for a in v})==1
        if all(np.array_equal(a,v[0]) for a in v): continue
        nombres[t.name]=e=f"p{len(nombres):02}"; g.input.append(helper.make_tensor_value_info(e,TensorProto.FLOAT,v[0].shape)); g.initializer.remove(t)
        for p,a in zip(pesos,v): p.append(a.astype(np.float16).tobytes())
    for n in g.node:
        for k,e in enumerate(n.input): n.input[k]=nombres.get(e,e)
    guarda(ms[0],nombre); return pesos
net=Net().eval().requires_grad_(False); os.makedirs(CARPETA,exist_ok=True); L=list(M.net)
x=torch.from_numpy((np.random.default_rng(0).standard_normal((1,N))*0.1).astype(np.float32))
with torch.no_grad():
    h0=h=net.entra(x)
    for l in L: h=net.tiempo(l,net.bandas(l,h))
    a=M(x[:,None]).squeeze(1); b=net.sale(h); print("PyTorch original frente al mio: error",round(float(10*torch.log10((a-b).pow(2).sum()/a.pow(2).sum())),1),"dB")
    extremo(net.entra,x,"entra"); extremo(net.sale,h,"sale")
    pb=capa([lambda h,l=l: net.bandas(l,h) for l in L],h0,"bandas"); pt=capa([lambda h,l=l: net.tiempo(l,h) for l in L],h0,"tiempo")
for i,(p,q) in enumerate(zip(pb,pt)): open(f"{CARPETA}/capa{i+1}.pesos","wb").write(b"".join(p+q))
