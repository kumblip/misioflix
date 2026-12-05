import {compose} from './card-engine.mjs';
// Call from a dedicated Worker. Caller owns cancellation and account generation.
self.onmessage=async ({data})=>{
  const {requestId,layout,commands,dpr}=data;
  try{const blob=await compose(layout,commands,{dpr});self.postMessage({requestId,blob});}
  catch(error){self.postMessage({requestId,error:String(error.message||error)});}
};
