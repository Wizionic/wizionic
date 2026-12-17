---
id: desktop
title: Desktop — browser and Home Assistant
---

# Desktop — browser and Home Assistant

These exist in the **Windows and Linux apps**, not in the website tab.

## Embedded browser

Open the browser icon in the top bar (if shown). Chat can navigate, read the page, click, and fill fields when those tools are listed. Useful for “open this site and summarize it” on the desktop.

## Home Assistant {#home-assistant}

Open **Home Assistant** from the desktop icons (house). This page talks to your Home Assistant instance on the local network. Control does not run in the website tab.

Enter the **Base URL** you use in a browser (example: `http://192.168.4.23:8123`). The right pane embeds that dashboard on desktop (Home Assistant blocks iframes in a normal browser).

Then paste a **long-lived access token** (see below). Save or **Test connection**. **Refresh devices** reloads the list. **Disconnect** removes the URL and token from this device.

The token and URL stay on this device. They are not sent to wizionic.com.

The wake word used in chat and Voice mode is **Settings → Voice → Assistant name**, not a field on this page.

## Long-lived access token {#token}

A long-lived access token is a password Home Assistant issues for apps. Wizionic uses it only from this PC to call the HA REST API on your LAN.

Create one in Home Assistant:

1. Open Home Assistant (the embed on the right, or in a browser at your Base URL).
2. Click your **username** at the bottom of the left sidebar (Profile).
3. Open the **Security** tab.
4. Scroll to **Long-lived access tokens**.
5. Click **Create Token**. Name it something like `Wizionic`.
6. **Copy the token immediately.** Home Assistant shows it only once.
7. Paste it into Wizionic’s **Long-lived access token** field and Save or Test.

If Test says Unauthorized, create a new token and paste it again. Treat the token like a password: do not put it in screenshots or chat.

Official HA notes: [authentication / your profile](https://www.home-assistant.io/docs/authentication/#your-account-profile).

## Devices {#devices}

After a successful connection, devices are **grouped by area** (kitchen, living room, …). Lights, switches, covers, and locks can be toggled on this page. Anything else is still available in chat.

If a room is missing, assign the entity to an area in Home Assistant, then **Refresh devices**. Search in chat also matches area names (`turn off the kitchen lights`).

## Chat and Voice {#chat}

In Chat, address the assistant name from Settings → Voice, then the command: `Hey Bro, play music on the Denon AVR`. Follow-ups like `make it louder`, `turn it off`, or `what color is it?` work in the same chat after a successful device command.

Voice mode (soundwave on the chat box) listens for that name, captures until you pause, then sends the turn. By default it waits for the wake word again so it does not transcribe music or background noise.

Chat can list and control any domain your Home Assistant exposes services for: lights, media players, climate, covers, scenes, scripts, fans, locks, vacuums, selects, numbers, lists, buttons, remotes, and more. The controllable set is read from your own Home Assistant, so new integrations appear without an app update, and the device and area names in your own catalog are enough to address them. Replies report the state and key attributes Home Assistant returns — brightness, color, volume, temperature, and the options a select or number offers. Services that return data (a to-do list, a forecast, calendar events) are read back — to-do lists as a short numbered list. Listing a domain's services also shows each service's field names, so unfamiliar devices get the right arguments. Brightness is asked for as a percentage (0–100), and "dim"/"brighten" sends a relative step. Vivid colors are sent as RGB (`purple` = `#8000FF`); white tones are sent as a color temperature, because RGB white renders warm on many bulbs. After a light change Wizionic waits for the bulb to report the requested state and colour, then retries once if it did not. Offline devices are hidden from the device list unless you ask for them. Maintenance actions (restarting Home Assistant, shell commands, backups) are refused. Locks, garage doors, alarms, and extreme temperature settings (below 5 °C / 41 °F or above 35 °C / 95 °F) are refused unless your own message asked for them — if the assistant tries one on its own, it asks you first and the action goes through when you say yes. Ordinary requests ("lock the front door", "close the garage", "set the thermostat to 70") pass straight through. It also asks or refuses other high-risk actions (unnamed scripts).

If you turn Home Assistant off under **Tools → Built-in**, chat says the tool is turned off and where to re-enable it. It can still use earlier tool results for context, but it will not claim to control a device.

## Setup wizard {#setup-wizard}

On first run (or Settings → **Run setup wizard**), the Windows or Linux app can install a Home Server (local login site), Lemonade, and/or Ollama on this PC.

The Home Server runs as the **Wizionic Home Server** Windows Service (systemd on Linux), so it starts at boot and serves other devices even when the desktop app is closed. The wizard installs or starts that service and waits for `http://localhost:5150` to answer. If it cannot start, it stays on the Home Server step with **Retry** and the log path instead of skipping the first account.

After Home Server is installed, if it has no users yet, the wizard asks for a **username and password**. That is the first account. No email code. Create it on this PC; phones on the LAN cannot. If you were signed in to wizionic.com, **Done** signs you out and restarts onto `localhost:5150`. Sign in with that username and password (Password tab).

When the wizard closes, the sign-in page re-checks the Home Server. If the first account was just created, it switches to **Password** with the username filled in and shows **Account created. Sign in with your password.** You do not need to restart Wizionic to see the normal sign-in form.

**Microsoft Store installs:** uninstalling the app does not remove the Home Server service or its login data. Use **Settings → Home Server → Uninstall** first. Reinstalling the Store app adopts the existing service and starts it.

Local AI can install Lemonade and/or Ollama and pull a small default set (Wizionic3.5 0.8B Router — a Wizionic fine-tune of Qwen3.5 — for routing, LFM3 1.7B for Ollama chat, LFM2.5 1.2B for Lemonade chat; Lemonade also Whisper Small and Kokoro). Larger models are optional. After you sign in, Wizionic refreshes the Lemonade/Ollama model list from the local server.

Other devices use the network URL under Settings → Home Server and the same username and password.
