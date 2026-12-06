# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Stack

Desktop app: Tauri v2 + React (Vite, TypeScript, Tailwind). The copy engine is a .NET library (`src/Xpress.Engine.Copy`) running in a local .NET sidecar process that the app starts and stops. Device detection lives in that sidecar, never in the engine. The first proof of concept is tested on macOS; Windows (the main market) comes later.

## Users

Operators of copy shops ("locales") who copy series, movies and other content onto customers' USB sticks, external disks, network shares and phones, many hours a day. Most are not advanced users. A shop may have one device copying, or more than 40 at once in busy setups (full USB hubs).

## Product Purpose

Copy content to many devices at the same time, as fast as the hardware allows, without bottlenecks and without the operator having to wait or babysit: they keep throwing files and folders at devices and everything gets queued and distributed. Success: the operator never waits for the tool, never loses track of which device holds what, and never ends up with a broken file on a customer's device.

## Positioning

Built on the Xpress Copy Engine: one temporary reader per source volume that reads each file once and fans it out to every disk target; isolated readers for slow devices so they never slow the rest; safe writes (`.xpart` + rename); a disconnected device keeps its session and resumes when it comes back, recognised by a session marker written on the device. The device list reflects what is on the device: deleting a file updates its file and byte counts, and copying the same path again counts once. Session history (the day log) keeps every copy and delete for statistics and payments.

## Operating Context

- Operators throw files continuously while copies are running; work is queued, never blocking.
- Devices are plugged and unplugged all day; a disconnection mid-copy is normal and is a pause, not a loss.
- The operator may work with just the device list, or with several panels (a file explorer to pick content, the device list to drop onto). The UI must be flexible: panels the user arranges, compact windows for users who want to save screen space (small width and height), configurable device views (how much information each device shows, with variants), and themes.
- Interaction mixes mouse drag-and-drop (from the system file manager or an in-app explorer) and keyboard.

## Capabilities and Constraints

- Engine capabilities: shared and isolated reading, live queueing, pause, cancel per file and per device, priority, retries with delay, safe writes, disconnection/reconnection with session marker and optional device identity, session counters, average speed and ETA.
- First proof of concept: device list + drop targets + event log; panels, explorer and themes come later but the layout must not block them.
- Undecided: payments/statistics UI, in-app file explorer, keyboard shortcut map, Windows-specific device identity.

## Brand Commitments

Name: Xpress Copy (part of Xpress Suite). The existing Xpress Copier and Converter look can serve as loose reference only; the user explicitly wants something new and efficient, not the same look.

## Evidence on Hand

No screenshots, testimonials or metrics to show yet. Real behaviour is backed by the engine tests in `tests/Xpress.Engine.Copy.Tests`. Do not invent customer quotes, speeds or shop counts.

## Product Principles

1. The operator never waits for the tool: throwing work is instant and always queued.
2. Glanceable at any scale: one device or forty must be readable in a second.
3. Safety over speed in ambiguous moments: never write a customer's work to the wrong device.
4. Configurable, compact by default: the user decides how much space and detail each part takes.
5. The session is the truth: counters and history survive pauses and disconnections.
