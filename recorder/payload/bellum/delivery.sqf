// v78 delivery: retained owner batches, authenticated leases, commit acknowledgements.
// Diagnostics never use chat, hints or HUD controls.
BAR_logSerial=0;
BAR_fnc_deliveryLog={
    params ["_tag","_value"];
    private _text=str _value; private _parts=ceil ((count _text)/600); BAR_logSerial=BAR_logSerial+1;
    for "_i" from 0 to (_parts-1) do {diag_log format ["%1|%2|%3|%4|%5",_tag,BAR_logSerial,_i,_parts,_text select [_i*600,600]];};
};
BAR_txInstance=str systemTimeUTC+":"+str diag_tickTime;
BAR_fnc_sendDelivery={private _p=+_this; _p set [1,[clientOwner,missionNamespace getVariable ["BAR_hcCredential",""]]]; _p remoteExecCall ["BAR_fnc_receive",2];};
BAR_fnc_sendAck={params ["_packet","_owner"]; _packet remoteExecCall ["BAR_fnc_deliveryAck",_owner];};
BAR_txQueue=[]; BAR_txRows=0; BAR_txNext=1; BAR_txBase=0; BAR_txWindow=1024;
BAR_txMetrics=createHashMap; BAR_txDetails=createHashMap; BAR_txNextHealth=diag_tickTime+10;
BAR_fnc_deliveryNote={
    params ["_reason",["_n",1],["_detail",[]]];
    BAR_txMetrics set [_reason,(BAR_txMetrics getOrDefault [_reason,0])+_n];
    // One most-recent example per reason; bounded log volume, no per-frame spam.
    BAR_txDetails set [_reason,_detail];
};
BAR_fnc_deliveryHealth={
    if (diag_tickTime<BAR_txNextHealth) exitWith {};
    BAR_txNextHealth=diag_tickTime+10;
    if (!isServer && {!isNil "BAR_sessionKey"}) then {
        [objNull,[],[BAR_sessionKey,BAR_txInstance,0,BAR_txNext-1,BAR_txRows,[BAR_txMetrics,BAR_txDetails,missionNamespace getVariable ["BAR_captureMissed",0]],2]] call BAR_fnc_sendDelivery;
    };
    private _oldest=if (count BAR_txQueue>0) then {diag_tickTime-((BAR_txQueue select 0) select 7)} else {0};
    ["BELLUM_DELIVERY78",[clientOwner,missionNamespace getVariable ["BAR_sessionKey",""],BAR_txRows,_oldest,diag_fps,count (missionNamespace getVariable ["BAR_queue",[]]),missionNamespace getVariable ["BAR_captureMissed",0]]] call BAR_fnc_deliveryLog;
    {["BELLUM_REASON78",[clientOwner,_x,_y,BAR_txDetails getOrDefault [_x,[]]]] call BAR_fnc_deliveryLog;} forEach BAR_txMetrics;
};
BAR_fnc_txPush={
    params ["_object","_rows"];
    if (isNull _object || {!local _object} || {isRemoteExecuted}) exitWith {["sourceOwnership",count _rows] call BAR_fnc_deliveryNote; false};
    private _lease=_object getVariable ["BAR_deliveryLease",[]];
    private _id=_object getVariable ["BAR_id",-1];
    if (_id<0) exitWith {["sourceMissingId",count _rows] call BAR_fnc_deliveryNote;false};
    if (count _lease!=3 || {(_lease select 2)!=clientOwner}) then {_lease=[_id,-1,clientOwner]; ["leasePendingRetained",count _rows,[_id]] call BAR_fnc_deliveryNote;};
    private _ok=false;
    isNil {
        if (BAR_txRows+count _rows<=BAR_replayQueueLimit) then {
            private _packed=_rows apply {private _r=+_x; if ((_r select 0)=="rs") then {_r set [8,toString (_r select 8)];}; _r};
            BAR_txQueue pushBack [BAR_txNext,_lease select 0,_lease select 1,_packed,count _rows,-100,0,diag_tickTime,_object];
            BAR_txNext=BAR_txNext+1; BAR_txRows=BAR_txRows+count _rows; _ok=true;
            ["producedRows",count _rows] call BAR_fnc_deliveryNote;
            if (missionNamespace getVariable ["BAR_deliveryTestAudit",false]) then {["BELLUM_TX_EXPECT78",[BAR_txInstance,BAR_txNext-1,_rows]] call BAR_fnc_deliveryLog;};
        } else {
            BAR_richDropped=BAR_richDropped+count _rows;
            ["ownerRetentionFull",count _rows,[BAR_txRows,BAR_replayQueueLimit]] call BAR_fnc_deliveryNote;
            ["BELLUM_EMERGENCY78",[missionNamespace getVariable ["BAR_sessionKey",""],clientOwner,_lease,_rows]] call BAR_fnc_deliveryLog;
        };
    }; _ok
};
BAR_fnc_deliveryAck={
    if (!isRemoteExecuted || {remoteExecutedOwner!=2}) exitWith {};
    if (count _this==3 && {(_this select 0)=="credentials"}) exitWith {BAR_hcCredential=_this select 2;};
    params ["_session","_instance","_base","_done"];
    if (_instance!=BAR_txInstance) exitWith {};
    if (_session!=(missionNamespace getVariable ["BAR_sessionKey",""])) exitWith {};
    if (!(_base isEqualType 0) || {!(_done isEqualType [])} || {count _done>BAR_txWindow}) exitWith {};
    BAR_txBase=BAR_txBase max _base;
    private _keep=[];
    {
        if ((_x select 0)<=_base || {(_x select 0) in _done}) then {
            BAR_txRows=BAR_txRows-(_x select 4); ["acknowledgedRows",_x select 4] call BAR_fnc_deliveryNote;
        } else {_keep pushBack _x;};
    } forEach BAR_txQueue;
    BAR_txQueue=_keep;
};
if (isServer) then {
    BAR_sessionKey=str systemTimeUTC+":"+str diag_tickTime;
    publicVariable "BAR_sessionKey";
    BAR_deliveryOwnerHealth=createHashMap; BAR_hcCredentials=createHashMap; BAR_hcNext=0;
    BAR_deliveryLeases=createHashMap; BAR_deliveryEpochs=createHashMap; BAR_deliveryPeers=createHashMap;
    BAR_fnc_deliveryLease={
        params ["_o","_id"];
        private _who=if (isMultiplayer) then {owner _o} else {clientOwner};
        private _old=BAR_deliveryEpochs getOrDefault [_id,[-1,-1]];
        if ((_old select 1)!=_who) then {
            private _now=call BAR_fnc_ms;
            if ((_old select 0)>=0) then {(BAR_deliveryLeases get str [_id,_old select 0]) set [2,_now];};
            private _epoch=(_old select 0)+1;
            BAR_deliveryLeases set [str [_id,_epoch],[_who,_now,-1,netId _o]];
            BAR_deliveryEpochs set [_id,[_epoch,_who]];
            _o setVariable ["BAR_deliveryLease",[_id,_epoch,_who],true];
        };
    };
    BAR_fnc_deliveryRetire={
        params ["_id"];
        private _old=BAR_deliveryEpochs getOrDefault [_id,[-1,-1]];
        if ((_old select 0)>=0) then {
            private _lease=BAR_deliveryLeases get str [_id,_old select 0];
            if ((_lease select 2)<0) then {_lease set [2,call BAR_fnc_ms];};
        };
    };
    BAR_fnc_txCommit={
        params ["_who","_instance","_seq"];
        private _p=BAR_deliveryPeers getOrDefault [str [_who,_instance],[]];
        if (count _p==0) exitWith {};
        private _seen=_p select 1;
        private _old=_seen getOrDefault [_seq,[]];
        if (count _old==0 || {(_old select 0)==1}) exitWith {};
        _old set [0,1]; ["committedRows",_old select 1] call BAR_fnc_deliveryNote;
        private _base=_p select 0;
        while {((_seen getOrDefault [_base+1,[0]]) select 0)==1} do {_base=_base+1; _seen deleteAt _base;};
        _p set [0,_base]; _p set [2,true];
    };

    // mark a packet as done with 0 rows so the ack can just skip it
    BAR_fnc_txSkip={
        params ["_who","_instance","_seq"];
        if (_who<0) exitWith {}; // headless client still waiting, let it retry
        private _p=BAR_deliveryPeers get str [_who,_instance];
        private _seen=_p select 1;
        _seen set [_seq,[0,0]]; // add it as pending w/ 0 rows
        [_who,_instance,_seq] call BAR_fnc_txCommit; // marks it done, moves the base, flags the ack
    };

    BAR_fnc_deliveryFlushAck={
        if (diag_tickTime>=BAR_hcNext) then {
            BAR_hcNext=diag_tickTime+1;
            {private _who=owner _x; if (isPlayer _x && {_who>2}) then {
                private _token=BAR_hcCredentials getOrDefault [_who,""];
                if (_token=="") then {_token=str [random 1e8,random 1e8,random 1e8,diag_tickTime]; BAR_hcCredentials set [_who,_token];};
                ["credentials",BAR_sessionKey,_token] remoteExecCall ["BAR_fnc_deliveryAck",_who];
            };} forEach (entities "HeadlessClient_F");
        };
        {
            private _p=_y;
            if ((_p select 2) && {diag_tickTime>=(_p select 3)}) then {
                private _done=[]; {if ((_y select 0)==1) then {_done pushBack _x;};} forEach (_p select 1);
                [[BAR_sessionKey,_p select 5,_p select 0,_done],_p select 4] call BAR_fnc_sendAck;
                _p set [2,false]; _p set [3,diag_tickTime+0.1];
            };
        } forEach BAR_deliveryPeers;
    };

    // ? Drew please make your code more readable :heart:
    BAR_fnc_receiveDelivery={
        params ["_packet","_who"];
        if (!BAR_running || {!(_packet isEqualType [])} || {count _packet!=7}) exitWith {["badEnvelope",1,[_who]] call BAR_fnc_deliveryNote;};
        _packet params ["_session","_instance","_seq","_id","_epoch","_packed","_protocol"];
        if (!(_instance isEqualType "") || {count _instance>128}) exitWith {["badInstance",1,[_who]] call BAR_fnc_deliveryNote;};
        if (_protocol==2 && {_session==BAR_sessionKey}) exitWith {BAR_deliveryOwnerHealth set [str [_who,_instance],[_who,_instance,_id,_epoch,diag_tickTime]]; ["BELLUM_OWNER78",[_who,_instance,_id,_epoch,_packed]] call BAR_fnc_deliveryLog;};
        if (_protocol!=1 || {_session!=BAR_sessionKey}) exitWith {["wrongSession",1,[_who]] call BAR_fnc_deliveryNote;};
        if (!(_seq isEqualType 0) || {_seq!=floor _seq} || {_seq<1} || {_seq>16000000} || {!(_id isEqualType 0)} || {!(_epoch isEqualType 0)} || {!(_packed isEqualType [])} || {count _packed<1} || {count _packed>1024}) exitWith {["badEnvelope",1,[_who]] call BAR_fnc_deliveryNote;};
        private _p=BAR_deliveryPeers getOrDefault [str [_who,_instance],[0,createHashMap,false,0,_who,_instance]];
        BAR_deliveryPeers set [str [_who,_instance],_p];
        if (_seq<=(_p select 0)) exitWith {_p set [2,true]; ["duplicateCommitted",1,[_who,_seq]] call BAR_fnc_deliveryNote;};
        private _seen=_p select 1;
        private _prior=_seen getOrDefault [_seq,[]];
        if (count _prior>0) exitWith {_p set [2,true]; ["duplicatePendingOrDone",1,[_who,_seq]] call BAR_fnc_deliveryNote;};
        if (_seq>(_p select 0)+BAR_txWindow) exitWith {["windowDeferred",1,[_who,_seq,_p select 0]] call BAR_fnc_deliveryNote;};
        private _lease=BAR_deliveryLeases getOrDefault [str [_id,_epoch],[]];
        if (count _lease==0 || {(_lease select 0)!=_who}) exitWith {
            ["unauthorizedLease",count _packed,[_who,_id,_epoch,_seq]] call BAR_fnc_deliveryNote;
            [_who,_instance,_seq] call BAR_fnc_txSkip; // no matching lease here and retrying wont make one so we need to skip 
        };
        private _rows=[]; private _reason=""; private _now=call BAR_fnc_ms; private _ageMin=1e12; private _ageMax=-1e12; private _chars=0;
        {
            if (_reason=="") then {
                if (!(_x isEqualType []) || {count _x<3}) then {_reason="invalidRow";} else {
                    private _r=+_x; private _tag=_r select 0;
                    if ((_r select 2)!=_id) then {_reason="entityMismatch";} else {
                        private _t=_r select 1;
                        if (!(_t isEqualType 0) || {!finite _t} || {_t<0} || {_t!=floor _t}) then {_reason="invalidTime";} else {
                            private _age=_now-_t; _ageMin=_ageMin min _age; _ageMax=_ageMax max _age;
                            // Historical packets are accepted. Clock-ahead packets wait, never silently expire.
                            if (_age< -120000) then {_reason="futureDeferred";};
                            if ((_lease select 2)>=0 && {_t>(_lease select 2)+30000}) then {_reason="outsideOwnershipEpoch";};
                            if (_tag=="rs") then {
                                if (count _r!=9 || {!((_r select 8) isEqualType "")} || {count (_r select 8)>256}) then {_reason="invalidState";} else {
                                    _r set [8,toArray (_r select 8)]; _chars=_chars+count (_r select 8);
                                    if (((_r select [1,7]) findIf {!(_x isEqualType 0) || {!finite _x} || {_x!=round _x} || {_x<0} || {_x>1e9}})>=0) then {_reason="invalidStateNumbers";} else {
                                    if ((_r select 3)!=_who || {!((_r select 5) in [0,1,2,5])} || {(_r select 6)<0} || {(_r select 7)<1} || {(_r select 7)>1024} || {(_r select 6)>=(_r select 7)}) then {_reason="invalidState";};
                                    };
                                };
                            } else {
                                private _valid=switch _tag do {
                                    case "rm": {count _r in [18,21,26,29,31]};
                                    case "v": {count _r==6}; case "s": {[_r] call BAR_fnc_validShot}; case "q": {count _r in [6,8]};
                                    case "b": {count _r in [8,9]}; case "x": {count _r==9}; case "e": {count _r==9}; case "loss": {count _r==4};
                                    case "gt": {count _r==7 && {(_r select 6) isEqualType []} && {count (_r select 6)<=128}};
                                    default {false};
                                };
                                if (!_valid) then {_reason="invalidRow";} else {
                                    private _numeric=if (_tag=="gt") then {_r select [1,5]} else {_r select [1]};
                                    if ((_numeric findIf {!(_x isEqualType 0) || {!finite _x} || {abs _x>1e9} || {_x!=round _x}})>=0) then {_reason="invalidNumbers";};
                                };
                            };
                            _rows pushBack _r;
                        };
                    };
                };
            };
        } forEach _packed;
        if (_reason=="" && {((_rows select 0) select 0)=="rs"}) then {
            private _first=_rows select 0;
            if (count _rows!=(_first select 7)) then {_reason="incompleteBundle";};
            {if (count _x!=9 || {!((_x select [0,6]) isEqualTo (_first select [0,6]))} || {(_x select 6)!=_forEachIndex} || {(_x select 7)!=count _rows}) then {_reason="mixedRevision";};} forEach _rows;
        };
        if (_chars>65536) then {_reason="stateSize";};
        // this code is so unreadable drew what da hell
        // anyways no matter how much you send a shitty packet its still shitty so we must skip it my boy
        if (_reason!="") exitWith {
            [_reason,count _packed,[_who,_id,_seq,_ageMin,_ageMax]] call BAR_fnc_deliveryNote;
            if (_reason!="futureDeferred") then {[_who,_instance,_seq] call BAR_fnc_txSkip;}; // but we retry futureDeferred so it passes when the serverCommand clock catches up
        };

        if (_ageMax>10000 || {_ageMin< -1000}) then {["delayedOrClockOffsetAccepted",count _rows,[_who,_id,_seq,_ageMin,_ageMax]] call BAR_fnc_deliveryNote;};
        private _write=[];
        {if ((_x select 0)=="loss") then {_write pushBack ["ownerLoss",_x select 1,_who,_x select 3];} else {_write pushBack _x;};} forEach _rows;
        // Admission is atomic; pressure asks sender to retry rather than counting a dropped record.
        if (count BAR_queue+count _write+1>BAR_queueLimit) exitWith {["serverBackpressure",count _rows,[_who,_seq,count BAR_queue]] call BAR_fnc_deliveryNote;};
        _write pushBack ["deliveryCommit",_who,_instance,_seq]; BAR_queue append _write;
        _seen set [_seq,[0,count _rows]]; ["admittedRows",count _rows,[_who,_id,_seq,_ageMin,_ageMax]] call BAR_fnc_deliveryNote;
    };
};
[] spawn {
    waitUntil {sleep 0.1; !isNil "BAR_startTime" && {!isNil "BAR_sessionKey"}};
    BAR_deliveryEH=addMissionEventHandler ["EachFrame",{
        call BAR_fnc_deliveryHealth;
        if (isServer) exitWith {call BAR_fnc_deliveryFlushAck;};
        if (!BAR_accepting && {BAR_txRows==0}) exitWith {};
        private _start=diag_tickTime; private _sent=0;
        {
            if ((diag_tickTime-_start)*1000>2 || {_sent>=16}) exitWith {};  
            _x params ["_seq","_id","_epoch","_rows","_n","_last","_tries"];
            // the server can get stuck if a packet is lost on the headless? client, so we keep retrying if it fails
            //add a 30s timeout if a packet hangs, i hate this fucking language so were just gonna send a fake one  :P
            if (_epoch<0 && {diag_tickTime-(_x select 7)>30}) then {
                _epoch=999999; _x set [2,_epoch]; ["leaseTimeout",_n,[_seq,_tries]] call BAR_fnc_deliveryNote;
            };
            if (_epoch<0) then {
                private _lease=(_x select 8) getVariable ["BAR_deliveryLease",[]];
                if (count _lease==3 && {(_lease select 0)==_id} && {(_lease select 2)==clientOwner}) then {_epoch=_lease select 1; _x set [2,_epoch];};
            };
            if (_epoch>=0 && {_seq<=BAR_txBase+BAR_txWindow} && {diag_tickTime-_last>=(1+(_tries min 3))}) then {
                if (_tries>0) then {["retransmittedRows",_n,[_seq,_tries]] call BAR_fnc_deliveryNote;};
                [objNull,[],[BAR_sessionKey,BAR_txInstance,_seq,_id,_epoch,_rows,1]] call BAR_fnc_sendDelivery;
                _x set [5,diag_tickTime]; _x set [6,_tries+1]; _sent=_sent+1;
            };
        } forEach BAR_txQueue;
    }];
    addMissionEventHandler ["Ended",{if (count BAR_txQueue>0) then {diag_log ("BELLUM_UNACKNOWLEDGED78|"+str [BAR_sessionKey,clientOwner,BAR_txRows]); {["BELLUM_EMERGENCY78",[BAR_sessionKey,clientOwner,_x]] call BAR_fnc_deliveryLog;} forEach BAR_txQueue;};}];
};
