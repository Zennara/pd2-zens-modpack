if ZenProbe then return end
ZenProbe={}
local P,DIR=ZenProbe,"E:/Odin/scratch/payday2/leveltour/tour/"
local TAG=Iter and "iter" or "base"
local function L(s) log("[ZP] "..tostring(s)) end
local function slurp(f) local h=io.open(f) if not h then return end local s=h:read("*all") h:close() return s end
local function put(f,x) local h=io.open(f,"w") h:write(x) h:close() end
local list={} for l in (slurp(DIR.."list.txt") or ""):gmatch("%S+") do list[#list+1]=l end
local function mark(e,x) put(DIR.."out/"..e.."."..TAG,x) L("result "..e.." "..x) end
local function findjob(lv) for _,id in ipairs(tweak_data.narrative._jobs_index) do local j=tweak_data.narrative.jobs[id] if j and not j.job_wrapper then
  for s,c in ipairs(tweak_data.narrative:job_chain(id) or {}) do for ai,x in ipairs(c.level_id and {c} or c) do if x.level_id==lv then return id,s,ai,j end end end end end end
local nxt
nxt=function() for _,raw in ipairs(list) do local e,st=raw:gsub("%+s$","") P.key=raw local c=DIR.."claim/"..raw.."."..TAG if not slurp(c) then put(c,"x")
  local job,stage,alt,j=findjob(e) local own=true
  if j and j.dlc and not managers.dlc:is_dlc_unlocked(j.dlc) then mark(raw,"NOTOWNED "..j.dlc) own=false end
  if own then L("load "..e) Global.zp_cur=e Global.zp_st=st>0 Global.zp_key=raw
   Global.game_settings.single_player=true Global.game_settings.team_ai=true Global.game_settings.team_ai_option=2 Global.game_settings.difficulty="overkill_145" Global.game_settings.one_down=false
   managers.job:activate_job(job or "jewelry_store",stage or 1) if alt and alt>1 then managers.job:synced_alternative_stage(alt) end
   Global.game_settings.level_id=managers.job:current_level_id() Global.game_settings.mission=managers.job:current_mission() Global.game_settings.world_setting=managers.job:current_world_setting()
   if not job then Global.game_settings.level_id=e Global.game_settings.mission="none" Global.game_settings.world_setting=nil end
   return true end end end
 L("ALLDONE") P.done=true P.quit=true end
local t0,step=nil,0
Hooks:Add("MenuUpdate","ZPm",function(t) t0=t0 or t
 if step==0 and t-t0>3 then step=1 managers.savefile:load_progress() end
 if step==1 and t-t0>6 then step=2 managers.network:host_game() Network:set_server()
  if nxt() then MenuCallbackHandler:start_the_game() end end
 if P.quit and t-t0>8 then os.exit(0) end end)
local w,al,f0,loud
local pos,mv,seen,n,mx,sum={},0,{},0,0,0
local bpos,bmv={},0 local G,last={},{} local t1
Hooks:Add("GameSetupUpdate","ZPg",function(t,dt) f0=f0 or t local e=Global.zp_cur if P.done or not e then return end
 if FirstPersonBody then FirstPersonBody.broken=true end local gs=game_state_machine and game_state_machine:current_state_name()
 if gs=="ingame_waiting_for_players" then w=w or t if t-w>2 and not P.i then P.i=true game_state_machine:current_state():start_game_intro() end end
 local me=managers.player:player_unit()
 if alive(me) then al=al or t me:character_damage():set_invulnerable(true) end
 if al and t-al>1.5 and not loud and Global.zp_st then loud=t t1=t end
 if al and t-al>1.5 and not loud then loud=t pcall(function() managers.player:set_player_state("standard") end) local ok,x=pcall(function() managers.groupai:state():on_police_called("alarm_pager_hang_up") end) if not ok then L("alarm "..tostring(x)) end end
 if loud then n=n+1 sum=sum+dt if t-loud>2 and dt>mx then mx=dt end
  if n%10==0 then for k,d in pairs(managers.enemy:all_enemies()) do if alive(d.unit) then local p=d.unit:position() if pos[k] then local s=mvector3.distance(pos[k],p) if s<1000 then mv=mv+s end end pos[k]=mvector3.copy(p) seen[k]=true if Global.zp_st then G[k]=G[k] or {d=0,s={}} if last[k] then local q=mvector3.distance(last[k],p) if q<1000 then G[k].d=G[k].d+q end end last[k]=mvector3.copy(p) local tr=d.unit:movement():nav_tracker() if tr then G[k].s[tr:nav_segment()]=true end end end end
   for k,d in pairs(managers.groupai:state():all_AI_criminals()) do if alive(d.unit) then local p=d.unit:position() if bpos[k] then local s=mvector3.distance(bpos[k],p) if s<1000 then bmv=bmv+s end end bpos[k]=mvector3.copy(p) end end end end
 if (loud and t-loud>(Global.zp_st and 60 or 18)) or t-f0>100 then P.done=true
  local extra="" if Global.zp_st then local still,segs,tot=0,0,0 for _,g in pairs(G) do tot=tot+1 if g.d<100 then still=still+1 end segs=segs+table.size(g.s) end extra=string.format(" STEALTH guards=%d still=%d areas=%d whisper=%s",tot,still,segs,tostring(managers.groupai:state():whisper_mode())) end
  mark(Global.zp_key,extra..string.format("%s lvl=%s cops=%d copm=%d botm=%d fps=%d worst=%dms",al and "OK" or "NOPLAYER "..tostring(gs),tostring(Global.game_settings.level_id),table.size(seen),mv/100,bmv/100,sum>0 and n/sum or 0,mx*1000))
  if nxt() then managers.criminals:save_current_character_names() managers.job:stop_sounds() managers.loot:on_retry_job_stage() managers.mission:on_retry_job_stage() MenuCallbackHandler:start_the_game() else local f=io.open(DIR.."../finished","w") f:close() os.exit(0) end end end)
