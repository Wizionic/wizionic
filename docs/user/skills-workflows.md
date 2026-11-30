---
id: skills
title: Skills, workflows, and agents
---

# Skills, workflows, and agents

## Skills

A skill is a short instruction pack (SKILL.md style) plus an allowed tool list. Run one from the Tools → Skills tab, or type `/skill-name` in chat.

Skills are stored on this device. They can sync if you enable the skills category on the Sync page.

## Skill versions and self-improvement

Each skill keeps a version history. Open **Tools → Skills → ⋮ → History** to compare versions, see which one is live, and set an older version live.

Use the **Self-improve** select on the skill card to let a running model propose a verified device fact (for example, the correct Kelvin range or service call). Review proposals in History. New skills start at **Ask me**; imported skills start at **Off**. The policy is per device; set it on the device that runs the skill.

## Creating a skill from chat

Ask the chat to create, make, or save a workflow as a skill. The model writes a draft; review it under **Tools → Skills → Drafts**, edit the SKILL.md if needed, then **Create skill**. Nothing is added until you approve it.

## Projects

A project is a workspace for a chat, files, notes, instructions, skills, and workflows.

- **Skills** tab: link the skills the project uses, then run one from a card or the run list. Text results stay in the project chat; attachments save to **Files**. Use **Save result** on the run panel to write a Markdown summary.
- **Workflows** tab: link a device workflow, run it, and open the result in the project chat.
- **Search** tab: search indexed files, linked notes, and project chats together.
- A live run panel shows the current step, tool activity, and **Cancel**; it collapses when the run finishes.
- **Recent runs** lists project skill runs with a rerun button, and **Recent workflow runs** below the workflow grid groups steps by run.

## Workflows

A workflow is a **device-local schedule** that runs one or more skills. Workflows are **not** synced to other devices; Agents can start a workflow on the device that owns it.

- **Manual only** is the default; use **Run** on the workflow card, or switch to **On a schedule**.
- **Add step** runs several skills in order. Enable **Use previous result** to pass the prior output, and **Continue on error** to keep going after a failure.
- **Create workflow…** from a skill card prefills the workflow name, run message, and first step from that skill.
- Running a workflow shows a **live run panel** with step progress, tool steps, and **Cancel**. The panel stays in place, caps its height, and scrolls; it collapses when the run finishes.

Check the workflow tab for next-run time and the run log after something fires. **View steps** shows each step’s result. **Recent workflow runs** groups steps by run and keeps history after you dismiss the live panel.

On Windows and Linux desktop, close-to-tray keeps this device online so scheduled workflows still fire until you Quit.

## Agents {#agents}

Agents lets one signed-in device run a **skill or workflow** on another device. Open [Tools](/tools) → **Agents**.

The **worker** is the device that owns the skill or workflow. It runs it with its own model, browser, and Home Assistant. The **orchestrator** sends the request and shows the steps that come back. This is not note sync. Chats and notes still move on [Devices and sync](/help/sync).

The worker picks a model it can run locally: the requested model, else its last-selected chat model, else its active profile, else its first available chat model. If the saved model only exists on another device, the run substitutes a local one and says so in the log. Skills sync between devices; workflows stay device-local, so only the device that owns a workflow publishes it.

1. Sign in on each device with the same account. Each app, and the login server they use (your Home Server, or wizionic.com), needs this version of Wizionic. An older app shows **No skills published**.
2. On the device that should start runs, check **This device is the orchestrator**. Only one device can hold that. **Another device is the orchestrator** means leave it on the other device, or turn it off there first.
3. Online devices list the skills and workflows they have enabled (name and a short description, not the body). Pick a device, a target (skill or workflow), and a message, then **Run**. You cannot run a target on this same device.
4. **Receipts** show each step as it arrives. The worker keeps the real log under Skills → Recent runs (source **Agent**). **Remove receipt** deletes only the copy on this device.
5. On a finished tool step, **Worked** tells the next run it can call that tool again. **Failed**, with a note, tells the next run the trace was wrong. Those notes are saved on the worker.

If the worker never answers, the receipt is **Failed**. If a run goes quiet, the receipt is **Behind**. The worker may still be running. Its log is the record.

**Could not publish this device** means the login server does not have the current Agents API yet. Update and restart your Home Server, then check the box again. On wizionic.com, Agents works after that site is updated.

Close-to-tray keeps a desktop worker online so it can accept a run until you Quit.

## If a skill “has no tools”

The skill’s `allowed-tools` must match modules that are actually available (for example Browser tools only exist in the desktop app). A remote run uses the **worker’s** tools, not the orchestrator’s.
