-- Logs the join handshake. Tickets and account ids are never written, only their length or type.
ZenJoinLog = ZenJoinLog or {}
local J = ZenJoinLog

function J.say(text, ...)
	local ok, line = pcall(string.format, text, ...)
	log("[JoinLog] " .. (ok and line or text))
end

local function now()
	return TimerManager:wall():time()
end

local function size(ticket)
	return type(ticket) == "string" and #ticket .. " characters" or "MISSING (" .. type(ticket) .. ")"
end

local function reply_name(reply)
	for name, code in pairs(HostNetworkSession and HostNetworkSession.JOIN_REPLY or {}) do
		if code == reply then
			return name
		end
	end
	return tostring(reply)
end

-- The ticket code talks to the server through the global Distribution. It gets its own view of the
-- globals with a Distribution that logs, so nothing else in the game is touched.
local function watch_server(name)
	local real_global = _G
	local proxy = {}

	function proxy.make_http_request(_, method, url, done, ...)
		local start, what = now(), tostring(url):match("[^/]+$") or "?"
		J.say("server request %s sent", what)
		return Distribution:make_http_request(method, url, function(err, status, response, ...)
			J.say("server request %s answered after %.1f s: error %s, status %s%s", what, now() - start, tostring(err), tostring(status),
				status ~= 200 and ", " .. tostring(response):sub(1, 200) or "")
			return done(err, status, response, ...)
		end, ...)
	end

	function proxy.create_secure_ticket_for_services(_, service, done, ...)
		local start = now()
		J.say("asking Steam/Epic for a platform ticket")
		return Distribution:create_secure_ticket_for_services(service, function(ticket, ...)
			J.say("platform ticket after %.1f s: %s", now() - start, size(ticket))
			return done(ticket, ...)
		end, ...)
	end

	setmetatable(proxy, { __index = function(_, key)
		local value = Distribution[key]
		if type(value) ~= "function" then
			return value
		end
		return function(_, ...)
			return value(Distribution, ...)
		end
	end })

	local env = setmetatable({}, { __newindex = real_global, __index = function(_, key)
		if key == "Distribution" then
			return proxy
		end
		return real_global[key]
	end })
	return pcall(setfenv, TDVS[name], env)
end

-- TDVS is loaded somewhere else, so this is tried again whenever a join starts.
function J.watch_tickets()
	if J.tickets or not TDVS or not TDVS.local_ticket then
		return
	end
	J.tickets = true
	J.say("Epic matchmaking %s, server watch %s %s", tostring(IS_EPIC_MM), tostring(watch_server("local_ticket")), tostring(watch_server("begin_ticket_session")))

	local local_ticket = TDVS.local_ticket
	function TDVS:local_ticket(callback, ...)
		local start = now()
		return local_ticket(self, callback and function(ticket, ...)
			J.say("own ticket ready after %.1f s: %s", now() - start, size(ticket))
			return callback(ticket, ...)
		end, ...)
	end

	local begin = TDVS.begin_ticket_session
	function TDVS:begin_ticket_session(account_id, ticket, callback, ...)
		J.say("checking the other player's ticket: %s", size(ticket))
		local result = begin(self, account_id, ticket, callback, ...)
		J.say("ticket check started: %s", tostring(result))
		return result
	end
end

-- Runs before the original, only looks.
local function before(class, name, fn)
	local original = class and class[name]
	if not original then
		J.say("%s not found", name)
		return
	end
	class[name] = function(...)
		pcall(J.watch_tickets)
		local ok, err = pcall(fn, ...)
		if not ok then
			J.say("could not log %s: %s", name, tostring(err))
		end
		return original(...)
	end
end

local file = RequiredScript:lower()

if file == "lib/network/base/networkpeer" then
	before(NetworkPeer, "on_verify_ticket", function(peer, result, reason)
		J.say("ticket of %s is %s (%s)", tostring(peer:name()), result and "good" or "BAD", tostring(reason))
	end)
elseif file == "lib/network/base/session_states/hoststatebase" then
	before(HostStateBase, "_send_request_denied", function(_, _, reason)
		J.say("host: refused, %s", reply_name(reason))
	end)
elseif file == "lib/network/base/hostnetworksession" then
	before(HostNetworkSession, "on_join_request_received", function(self, name, _, account_type)
		J.say("host: %s (%s) asks to join, state %s", tostring(name), tostring(account_type), tostring(self._state_name))
	end)
	before(HostNetworkSession, "on_join_request_reply_auth_chunk_received", function(_, chunk, total, length)
		J.say("host: got ticket part %s of %s (%s characters)", tostring(chunk + 1), tostring(total), tostring(length))
	end)
	before(HostNetworkSession, "on_join_auth_received", function(_, ticket)
		J.say("host: got the whole ticket, %s", size(ticket))
	end)
	before(HostNetworkSession, "remove_peer", function(_, peer, id, reason)
		J.say("host: player %s (%s) removed, %s", tostring(id), tostring(peer and peer:name()), tostring(reason))
	end)
else
	local request = ClientNetworkSession.request_join_host
	function ClientNetworkSession:request_join_host(host, is_invite, done, ...)
		pcall(J.watch_tickets)
		local start = now()
		J.say("joining %s (%s)", tostring(managers.network.matchmake:game_owner_name()), tostring(managers.network.matchmake:game_owner_account_type_str()))
		return request(self, host, is_invite, done and function(result, ...)
			J.say("join ended after %.1f s: %s", now() - start, tostring(result))
			return done(result, ...)
		end, ...)
	end

	local function from_host(self, sender)
		local same = self._server_peer and sender and self._server_peer:ip() == sender:ip_at_index(0)
		return same and "from the host" or "NOT from the host we asked"
	end
	before(ClientNetworkSession, "on_join_request_auth_chunk_received", function(self, chunk, total, length, _, _, sender)
		J.say("got host ticket part %s of %s (%s characters) %s", tostring(chunk + 1), tostring(total), tostring(length), from_host(self, sender))
	end)
	before(ClientNetworkSession, "on_auth_request_received", function(self, reply, ticket, sender)
		J.say("host answered %s, ticket %s, %s", reply_name(reply), size(ticket), from_host(self, sender))
	end)
	before(ClientNetworkSession, "on_join_request_reply", function(self, reply, _, _, _, _, _, _, _, user_id, ...)
		local known = self._server_peer and self._server_peer:user_id()
		J.say("host's final answer: %s, host id %s", reply_name(reply), known and user_id ~= known and "DIFFERENT" or "matches")
	end)
end
