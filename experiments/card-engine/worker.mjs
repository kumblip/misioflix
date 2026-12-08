import {compose} from './card-engine.mjs';
const active=new Map();
self.onmessage=async ({data})=>{
  if(data.cancel!==undefined){active.get(data.cancel)?.abort();return;}
  const {requestId,layout,commands,dpr}=data,controller=new AbortController();active.set(requestId,controller);
  try{const blob=await compose(layout,commands,{dpr,signal:controller.signal});if(!controller.signal.aborted)self.postMessage({requestId,blob});}
  catch(error){if(!controller.signal.aborted)self.postMessage({requestId,error:String(error.message||error)});}
  finally{active.delete(requestId);}
};
