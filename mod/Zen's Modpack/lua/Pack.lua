-- Shows a notice in the main menu when a new version of the modpack is out, and turns off the
-- separate update checks of the mods in the pack, so everybody stays on the same versions.
if not rawget(_G, "ZensModpack") then
	local ZMP = { dir = "zens_modpack/", folders = {} }
	_G.ZensModpack = ZMP

	local f = io.open(ZMP.dir .. "installed.json", "r")
	if f then
		local ok, data = pcall(json.decode, f:read("*all"))
		f:close()
		ZMP.info = ok and type(data) == "table" and data or nil
	end
	for _, path in ipairs(ZMP.info and ZMP.info.folders or {}) do
		ZMP.folders[path:lower()] = path
	end
end

local ZMP = ZensModpack
if not ZMP.info then
	return
end

function ZMP:owns(path)
	path = tostring(path or ""):gsub("\\", "/"):gsub("//+", "/"):gsub("^%./", ""):gsub("/$", "")
	return self.folders[path:lower()] ~= nil
end

function ZMP:parts(version)
	local t = {}
	for n in tostring(version):gmatch("%d+") do
		t[#t + 1] = tonumber(n)
	end
	return t
end

function ZMP:is_newer(a, b)
	a, b = self:parts(a), self:parts(b)
	for i = 1, math.max(#a, #b) do
		if (a[i] or 0) ~= (b[i] or 0) then
			return (a[i] or 0) > (b[i] or 0)
		end
	end
	return false
end

function ZMP:missing()
	local gone = {}
	for _, path in pairs(self.folders) do
		if not file.DirectoryExists(path) then
			gone[#gone + 1] = path:match("([^/]+)$")
		end
	end
	for _, name in ipairs(self.info.failed or {}) do
		gone[#gone + 1] = name
	end
	table.sort(gone)
	return gone
end

function ZMP:start_setup(args)
	-- "start" returns at once, so the game does not wait for the installer.
	os.execute('start "" "' .. self.dir:gsub("/", "\\") .. 'ZensModpackSetup.exe" ' .. args)
end

function ZMP:message(title, text, buttons)
	QuickMenu:new(title, text, buttons, true)
end

function ZMP:ask(title, text, button, args)
	self:message(title, text, {
		{
			text = button,
			callback = function()
				self:start_setup(args)
				self:message(title, "The installer is open in its own window and downloads while you play. It installs once you close the game.", {
					{ text = "OK", is_cancel_button = true }
				})
			end
		},
		{ text = "Later", is_cancel_button = true }
	})
end

function ZMP:notify(title, text, clbk)
	if not (BLT and BLT.Notifications) then
		return
	end
	local icon, rect = tweak_data.hud_icons:get_icon_data("csb_pagers")
	BLT.Notifications:add_notification({
		title = title, text = text, icon = icon, icon_texture_rect = rect, color = Color.white, priority = 2000, callback = clbk
	})
end

function ZMP:check()
	if self.checked then
		return
	end
	self.checked = true
	local gone = self:missing()
	if #gone > 0 then
		local text = "Missing from Zen's Modpack:\n" .. table.concat(gone, "\n", 1, math.min(#gone, 12)) .. (#gone > 12 and "\n..." or "")
		self:notify("Modpack needs a repair", #gone .. (#gone == 1 and " mod is missing. Click to repair." or " mods are missing. Click to repair."), function()
			self:ask("Zen's Modpack", text, "Repair", "--repair --wait")
		end)
	end
	dohttpreq(self.info.latest, function(body, id, request)
		local ok, latest = pcall(json.decode, body or "")
		if not ok or type(latest) ~= "table" or not latest.version then
			log("[Zen's Modpack] Could not check for a new version.")
			return
		end
		log("[Zen's Modpack] Installed " .. self.info.version .. ", newest " .. latest.version)
		if self:is_newer(latest.version, self.info.version) then
			self.update = latest
			self:notify("Modpack update available", "Version " .. latest.version .. " is out. Click to update.", function()
				self:ask("Zen's Modpack " .. latest.version, tostring(latest.notes or ""), "Update", "--update --wait")
			end)
		end
	end)
end

if RequiredScript == "lib/managers/menumanager" then
	local function skip_checks()
		if BLTUpdate and not ZMP.blt_done then
			ZMP.blt_done = true
			-- An update that counts as switched off is skipped by SuperBLT's own check.
			local function guard(class)
				local original = class.IsEnabled
				function class:IsEnabled(...)
					if self.parent_mod and ZMP:owns(self.parent_mod:GetPath()) then
						return false
					end
					return original(self, ...)
				end
			end
			guard(BLTUpdate)
			if rawget(_G, "BLTSimpleUpdate") and rawget(BLTSimpleUpdate, "IsEnabled") and BLTSimpleUpdate.IsEnabled ~= BLTUpdate.IsEnabled then
				guard(BLTSimpleUpdate)
			end
		end
		if rawget(_G, "ModAssetsModule") and not ZMP.beardlib_done then
			ZMP.beardlib_done = true
			local original = ModAssetsModule.CheckVersion
			function ModAssetsModule:CheckVersion(...)
				if self._mod and ZMP:owns(self._mod.ModPath or self._mod:GetPath()) then
					return
				end
				return original(self, ...)
			end
		end
	end

	skip_checks()
	Hooks:Add("MenuManagerInitialize", "ZensModpackSkipChecks", skip_checks)
	Hooks:Add("MenuManagerOnOpenMenu", "ZensModpackCheck", function(menu_manager, menu)
		if menu == "menu_main" and not Global.game_settings.single_player then
			DelayedCalls:Add("ZensModpackCheck", 2, function()
				ZMP:check()
			end)
		end
	end)
end
