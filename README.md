# TIA-MCP-Server: Siemens TIA Portal V21 & S7-PLCSIM Advanced Openness MCP Server

[![Platform](https://img.shields.io/badge/Platform-Siemens%20TIA%20Portal%20V21-00646E.svg)](https://support.industry.siemens.com)
[![Simulation](https://img.shields.io/badge/Simulation-S7--PLCSIM%20Advanced%20V8.0-008080.svg)](https://support.industry.siemens.com)
[![Protocol](https://img.shields.io/badge/MCP-2024--11--05-blue.svg)](https://modelcontextprotocol.io)
[![Runtime](https://img.shields.io/badge/.NET%20Framework-4.8%20x64-512BD4.svg)](https://dotnet.microsoft.com)
[![Version](https://img.shields.io/badge/Version-v3.1.0-blue.svg)](#version-history--bug-fixes)
[![Tools](https://img.shields.io/badge/Tools-195%20Registered-brightgreen.svg)](#complete-tools-reference-dictionary-195-tools)
[![License](https://img.shields.io/badge/License-MIT-orange.svg)](LICENSE)

A high-performance, persistent **Model Context Protocol (MCP)** server providing AI coding agents (such as **Google Antigravity**, **Claude Desktop**, **Cursor**, and **VS Code**) with direct programmatic control over **Siemens TIA Portal V21** and **S7-PLCSIM Advanced V8.0**.

Equipped with **195 specialized industrial automation tools**, this server bridges generative AI with deterministic industrial hardware and software—enabling automated PLC logic authoring, model-based architecture ingestion (Draw.io / PlantUML / Mermaid), automated design-to-HMI pipelines (Figma to WinCC Unified), live simulation memory I/O, and automated Hardware-in-the-Loop (HIL) sequence verification with telemetry report generation.

---

## Architecture & Technology Stack

```
 +---------------------------------------------------------------------------------------+
 |                     AI Agents / Pair Programmers (Antigravity, Claude, Cursor)        |
 +---------------------------+-------------------------------+---------------------------+
                             |                               |
               HTTP JSON-RPC | Server-Sent Events (SSE)      | Standard I/O (MCP stdio)
               POST /mcp     | GET /sse                      | stdin / stdout
                             v                               v
 +---------------------------------------------------------------------------------------+
 |                    TiaOpennessMcp Persistent Daemon (Port 5001)                       |
 |                                                                                       |
 |  [ServerConfig]                 [HttpMcpServer]              [McpServer]              |
 |  - config.json (Host/Port)      - Multi-client SSE Sessions  - stdio framing          |
 |  - Explicit PID attach only     - POST /mcp & /status        - stderr logging         |
 |                                                                                       |
 |  [TiaManager Singleton]                     [PlcSimManager Singleton]                 |
 |  - Persistent COM connection                - S7-PLCSIM Advanced API V8.0             |
 |  - TiaPortal & Project handles              - Shared Memory Controller Link           |
 |  - Dynamic Openness Assembly Resolver       - High-Speed Symbolic Tag Cache           |
 |  - 131 Openness Tools (PLC, HMI, TestSuite) - 12 Virtual Simulation & Testing Tools   |
 +------------------------------+-------------------------------+------------------------+
                                |                               |
       Siemens TIA Openness COM | PublicAPI                     | Simulation Runtime API
                                v                               v
 +----------------------------------------------+ +--------------------------------------+
 |           Siemens TIA Portal V21             | |   Siemens S7-PLCSIM Advanced V8.0    |
 | - Hardware Configuration & Device Tree       | | - Virtual S7-1500 Controller (Run)   |
 | - PLC Logic (OB, FB, FC, DB, SCL, SimaticML) | | - Zero-Overhead Memory Read/Write    |
 | - WinCC Unified PC Runtime (Screens, Items)  | | - Deterministic Clock Scaling        |
 | - Siemens TestSuite Automated Rule Execution | | - Automated Online Sequence Runner   |
 +----------------------------------------------+ +--------------------------------------+
```

### Architectural Tenets:
1. **Always-On Connection Persistence (`connexion must stay`)**: TIA Portal and project instances are heavy COM entities requiring significant startup time. `TiaManager` and `PlcSimManager` maintain live handles in memory so every AI turn executes with sub-second latency without reloading the project.
2. **Dual-Transport Flexibility**: Standard MCP stdio for agent runners, alongside a concurrent HTTP/SSE daemon (port `5001`) for web interfaces, live telemetry dashboards, and multi-agent orchestrators.
3. **Clean-Room Assembly Loading**: Dynamically resolves Siemens assemblies from local installation paths (`PublicAPI\V21\net48\` and `PLCSIMADV\API\8.0\`), avoiding unauthorized binary redistribution while ensuring 100% binary compatibility with Siemens updates.

---

## Core Capabilities

```mermaid
flowchart TD
    subgraph AGENTS["🤖 AI Engineering Agents"]
        AgentAntigravity["Google Antigravity<br/>(Advanced Agentic Coding)"]
        AgentClaude["Claude Desktop / Cursor<br/>(stdio MCP Client)"]
        AgentCustom["HTTP / SSE Client<br/>(Web UI / CI Dashboard)"]
    end

    subgraph SERVER["⚡ TiaOpennessMcp Server (Persistent Daemon)"]
        TransportStdio["MCP stdio Handler<br/>Framing & JSON-RPC"]
        TransportHttp["HTTP / SSE Engine<br/>Port 5001"]
        ToolRegistry["Tool Registry<br/>195 Industrial Automation Tools"]
        TiaMgr["TiaManager (Singleton)<br/>Openness COM Bridge"]
        PlcSimMgr["PlcSimManager (Singleton)<br/>PLCSIM API V8.0 Bridge"]
    end

    subgraph TIA["🏭 Siemens TIA Portal V21"]
        subgraph PLC["PLC Software Engine"]
            PlcLogic["SCL / SimaticML Logic<br/>OB / FB / FC / DB Blocks"]
            PlcTypes["Data Types (UDTs)<br/>Tag Tables (%I, %Q, %M)"]
            PlcCompile["ICompilable Compiler<br/>Line Diagnostics & Warnings"]
        end
        subgraph HMI["WinCC Unified Runtime"]
            HmiScreens["Screen Management<br/>Labels, Buttons, Shapes, IO Fields"]
            HmiDynamization["Range Dynamization & Color Scales<br/>In-Place JS Script Updates"]
            HmiComm["Text Lists & PLC Connections<br/>Unified Runtime Compiler"]
        end
        subgraph TEST["TestSuite Engine"]
            TestSuite["Automated Rule Checking<br/>.tat Test Execution"]
        end
    end

    subgraph SIM["🚀 Siemens S7-PLCSIM Advanced V8.0"]
        SimRuntime["Virtual S7-1500 Controller<br/>Zero-Overhead Memory Access"]
        SimScale["Deterministic Clock Scaling<br/>1.0x to 10.0x Speedup"]
        SimSeq["Universal Sequence Validation<br/>80ms Telemetry & Verification Reports"]
    end

    AgentAntigravity -->|MCP stdio| TransportStdio
    AgentClaude -->|MCP stdio| TransportStdio
    AgentCustom -->|HTTP / SSE| TransportHttp
    TransportStdio --> ToolRegistry
    TransportHttp --> ToolRegistry
    ToolRegistry --> TiaMgr
    ToolRegistry --> PlcSimMgr
    TiaMgr --> PLC
    TiaMgr --> HMI
    TiaMgr --> TEST
    PlcSimMgr --> SIM
```

### 1. TIA Portal Core & PLC Engineering (31 Tools)
- **Lifecycle & Instances**: Discover running PIDs (`tia_list_processes`), attach silently (`tia_connect`), open projects headless or with GUI (`tia_open_project`), save (`tia_save_project`), and close (`tia_close_project`).
- **Hardware Topology**: Inspect racks, subnets, slots, CPU modules, and distributed I/O stations (`tia_list_devices`, `tia_get_device_tree`).
- **Software Logic & Blocks**: Enumerate blocks with language and consistency state (`tia_list_blocks`), read block code (`tia_get_block_code`), import/overwrite SimaticML (`tia_import_block`), import complete SCL source (`tia_import_scl_block`), rename blocks in place (`tia_rename_block`), and delete obsolete blocks (`tia_delete_block`). SCL replacement backs up and deletes the old block before importing; failed imports attempt restoration, while compile errors are reported without rollback.
- **Block code as source text**: `tia_get_block_code` returns the source text TIA Portal generates for SCL, STL and DB blocks and for PLC data types (`format: "auto"`, the default). LAD, FBD and GRAPH blocks, and blocks whose source cannot be generated, return SimaticML. `format: "xml"` always returns SimaticML. `format: "sd"` returns the SIMATIC SD document (`.s7dcl`, plus the `.s7res` comments) for LAD, FBD, SCL, DB and UDT, which is much smaller than SimaticML for LAD/FBD.
- **Large imports from files**: `tia_import_block`, `tia_import_scl_block` and `tia_import_plc_type` take either the inline text or a server-local `file_path`. `tia_import_scl_block` has a `backup` parameter: an inconsistent block is compiled once before the backup, and the import stops if it stays inconsistent.
- **OB attributes**: `tia_set_block_attribute` sets `CyclicTime`, `PhaseOffset` or `PriorityNumber` of an OB in place, with an explicit unit (`ms` or `us`) and read-back. The unit follows the CPU: microseconds on S7-1500 and S7-1200 G2, milliseconds on the classic S7-1200. `tia_import_block` warns about OB cycle times in the wrong unit for the target CPU.
- **Data Types & Tags**: Author User Data Types (`tia_list_plc_types`, `tia_import_plc_type`), rename or delete them (`tia_rename_plc_type`, `tia_delete_plc_type`), compile a single imported type with `tia_compile` and `type_name`, and manage tag tables (`tia_list_tag_tables`, `tia_get_tags`).
- **Native Diagnostics**: Compile software containers via `ICompilable` and return exact error messages, line numbers, and warnings (`tia_compile`). When nothing needed compiling, the result says so (`UpToDate`, `Note`). `tia_get_compile_state` lists the consistency and compile dates of every block and data type without compiling.

### 2. WinCC Unified HMI Engineering (51 Tools)
- **Screen Management**: Create and delete Unified screens, and list or target screens recursively through nested screen groups (`hmi_list_screens`, `hmi_create_screen`, `hmi_delete_screen`).
- **Widgets & UI Elements**: Programmatically position labels with HTML typography (`hmi_add_label`), pushbuttons (`hmi_add_button`), tag-bound toggle switches (`hmi_add_toggle_switch`), geometric shapes (`hmi_add_shape`), and process I/O fields (`hmi_add_io_field`). Pass texts as plain Unicode (ä, ö, °); the server wraps and escapes them.
- **In-place item updates**: `hmi_update_screen_item` changes position, size, colors, `Visible`, `Enabled`, IO-field `OutputFormat`, text alignment, the screen of a screen window, `Text` and `Font` (nested or as `Font.Size`) without deleting the item, and reads each value back.
- **Runtime settings**: Read the WinCC Unified Runtime settings (`hmi_get_runtime_settings`) and set the start screen in place (`hmi_set_start_screen`).
- **Discrete Alarms**: Create or update discrete alarms with validated trigger tags, alarm classes, trigger modes, and multilingual event text (`hmi_create_discrete_alarm`).
- **Range Dynamization**: Dynamize properties (e.g. `BackColor`, font color) to integer/real tags using `ConditionType.Range` (`hmi_set_tag_dynamization`).
- **Mapping Entry Updates**: Update an existing tag or expression dynamization entry's value, alternate value, or flashing settings in place (`hmi_update_dynamization_entry`).
- **Expression Condition Rows**: Replace ordered Expressions-tab conditions and their typed property values in place (`hmi_set_expression_dynamization_entries`).
- **In-Place Script Updates**: Safely update button JavaScript handlers in-place without deleting or disrupting layout coordinates (`hmi_update_button_scripts`).
- **JSON-Based HMI Engineering**: Export, import, and patch screens, tags, and discrete alarms using versioned `tia-mcp-hmi/1` JSON files (`hmi_export_json`, `hmi_read_export_file`, `hmi_begin_import`, `hmi_upload_import_file`, `hmi_import_json`, `hmi_patch_json`). Remote clients can transfer files through bounded Base64 chunks. Imports are transactional, verified, compiled, and never save the project.
- **Communication & Text Lists**: Create device-level text lists (`hmi_create_text_list`), export text lists (`hmi_export_text_lists`), and establish HMI-to-PLC communication links (`hmi_create_connection`).
- **Compile Diagnostics**: Full Unified runtime compilation diagnostics with item-level error reporting (`hmi_compile`). The HMI is selected by software, device item or device name (`target_name`), or automatically when the project has only one HMI.

HMI JSON exports are organized as `manifest.json`, `screens/`, `tags/`, `alarms/discrete.json`, and optional shared `styles.json`. File hashes are verified by default on import; use `verify_hashes: false` only when intentionally editing exported files without updating their manifest hashes. Imports support a dry run and optional item pruning; patch files support guarded set/bind/delete operations and verification requirements.

An imported item without a `text`, `dynamizations` or `events` key keeps that part unchanged; an empty list removes it. Existing Singlebit and Bitmask mapping tables are updated in place, so an unchanged export imports again without errors. Flags enums such as `WindowFlags` take names separated by `,` or `|`. Import does not reorder existing screen items; `zOrder` in the manifest or a screen file reports (`keep`) or refuses (`require`) a different item order. The patch format is described in the [hmi-json skill](.agents/skills/hmi-json/SKILL.md#guarded-patch-workflow) and in `docs/TOOLS_REFERENCE.md`.

Tag and Expression dynamizations preserve value converters and typed Simple/Range/Bitmask mappings.
Faceplates retain their contained-type identity; internal tags retain their data type and unset limits.
Faceplate and custom-widget interface values are serialized as typed `interface` entries.
Custom widgets export supported full properties but must already exist when importing; their
creation identity and complex control compositions are not serialized. Inspect manifest warnings;
the JSON export is not a complete project backup. Tag, Expression, Script, and
ResourceList dynamizations are serialized. Bitmask mappings preserve their unsigned
64-bit `condition`/`relevant` masks and SingleBit/MultiBit mode. Script dynamizations retain code, global
definitions, async mode and trigger settings; referenced resource lists must already
exist on import. Unsupported dynamizations and tag-based limits fail explicitly.

By default, exports also include `library/HmiAssets.zal21`: a hashed native V21 archive
of the **complete project type library**, including faceplate/dynamic SVG definitions,
all committed versions, and PLC type dependencies (not just types used by the selected HMI).
The manifest records type/version GUIDs. Import restores missing definitions before
creating instances, refuses GUID/name/version conflicts, and never saves the project.
Dry runs retrieve and inspect a temporary read-only library without changing the project.
Use `include_library: false` to omit the archive when the required types already exist.
All library versions must be committed; no automatic release or replacement is performed.

The supplied SVG XSDs/DTD are in [schemas/svghmi](schemas/svghmi).
Native packaging transfers the actual library definitions;
it does not extract/rebuild raw `.svghmi` files or render faceplate/SVG contents.
Import standalone source SVGs through the TIA library editor first.

#### Offline screen rendering for AI layout review

`hmi_render_json` renders an exported directory without connecting to TIA Portal or
executing JavaScript, expressions, or tag reads. The equivalent Windows CLI is:

```powershell
.\src\bin\Debug\net48\TiaOpennessMcp.exe --render-hmi C:\Projects\Plant\hmi\HMI_RT_1 --output C:\Projects\Plant\previews --language en-US --scale 2
# Optional: --screen ParameterScreen (or group/name to disambiguate).
```

Each screen produces a clean lossless `.png`, a numbered `.layout.png`, and a
`.layout.json` containing matching IDs, item paths, z-order, screen-space bounds,
visibility, clipping, possible text overflow, placeholders, and unresolved dynamic
properties. `render-index.json` links the results. Default scale is 2x for readable
AI inspection; coordinates in reports remain unscaled screen pixels. Review the
clean image first, then use overlay IDs and JSON to locate layout problems precisely.

The renderer resolves shared styles, localized text/markup, rounded shapes, lines,
buttons, IO fields, and static nested screen windows (including clipping, zoom, and
scroll offsets). Dynamic process values are shown as `?`. Default language is `en-US`
when available, otherwise the first manifest language. Explicitly select a language
for reproducible review. Output files are never overwritten.

New compact exports include a hashed `defaults.json` referenced by `defaultsFile`,
so omitted properties can be resolved offline. Old compact exports still render,
but emit an approximation warning; prefer a full export or re-export for exact defaults.
These captured defaults are preview metadata; imports still use the destination TIA's
own type defaults.

**Fidelity limits:** this is an engineering preview, not a runtime screenshot.
Faceplates, custom SVG/widgets, alarm/trend controls, and other unavailable control
compositions are hatched placeholders. Graphic assets are not present in the export.
Missing fonts, inline rich-text formatting, window adaption/chrome, switch skins,
fill patterns and compositing approximations are disclosed in each report. Install
the original fonts for reliable text metrics. `textOverflow` is a heuristic, not a
runtime compiler verdict. Use runtime validation for final visual sign-off.

### 3. Project, Library & Text Discovery (6 Tools)
- **Libraries**: Enumerate global libraries and search project-library types or faceplates using bounded results and exact open-project scope; discover PLC instances of exact project-library types.
- **Project Texts**: Discover project text categories and export project texts using explicit cultures without overwriting an existing file.

### 4. PLC, Project & HMI Operations (18 Tools)
- **Read-only PLC Data**: Inspect exact tag/member/table attributes and user-constant type/value data with exact PLC/table/group resolution.
- **PLC Structure & Constants**: Create block/tag-table groups and tag tables, and create/update supported user constants with exact target resolution and read-back.
- **Project Setup**: Create a project only in an existing empty directory using the connected TIA Portal instance.
- **HMI Structure & Navigation**: Create screen groups/screens and HMI tag tables, add verified navigation buttons, and rename screens, groups, or tag tables in place with explicit fail-on-conflict behavior.
- **HMI Tags**: Delete one HMI tag (`hmi_delete_tag`) or rename it in place (`hmi_rename_tag`). Both scan for references first and support `dry_run`. A referenced tag is not deleted by default. A rename reports which references still use the old name.
- **Verification**: Each mutation has a case-by-case disposable-project test plan; live TIA verification remains for the operator.

### 5. S7-PLCSIM Advanced Live Simulation & Testing (12 Tools)
- **Supported simulator**: S7-PLCSIM Advanced V8.0 or newer only (S7-1500 and ET 200SP virtual controllers). Standard S7-PLCSIM (V18-V21), and therefore S7-1200 simulation, has no public API and is not supported. `plcsim_list_instances` reports when standard S7-PLCSIM is running.
- **Direct Runtime Link**: Connects to virtual S7-1500 controllers via shared memory API V8.0 (`plcsim_connect`).
- **Operating Modes**: Query status (`plcsim_get_status`) and switch CPU operating modes (`plcsim_set_operating_state`: `Run`, `Stop`, `MemoryReset`).
- **Clock Scaling**: Accelerate simulation deterministically (`plcsim_set_scale_factor`: e.g. `2.0x` or `5.0x` speed).
- **Zero-Overhead Memory I/O**: High-speed symbolic tag reading and writing (`plcsim_read_tag`, `plcsim_write_tag`, `plcsim_read_tags`, `plcsim_write_tags`).
- **Universal Sequence Validation**: Execute parameterized sequence tests on any state machine (`plcsim_run_sequence`), sample 80ms telemetry, verify state transitions, and generate validation reports.
- **Diagnosis**: `plcsim_list_instances` returns an object with `runtimeAvailable`, the API folder and version, the instances, running standard S7-PLCSIM processes and a `message`. When the PLCSIM Advanced API is missing, every `plcsim_*` tool error explains why.

### 6. Siemens TestSuite Automation (2 Tools)
- Enumerate configured project test cases (`tia_testsuite_list_tests`).
- Import and reload `.tat` rule files with `ImportOptions.Override` (`tia_testsuite_load_test`).

### 7. Siemens Online Documentation (4 Tools)
- **Search and read the official docs**: `docs_search`, `docs_read_page`, `docs_get_toc` and `docs_list_publications` read the public Siemens documentation sites (`docs.tia.siemens.cloud` and `docs.industrial-operations-x.siemens.cloud`) through their Fluid Topics REST API. They cover TIA Portal, STEP 7, WinCC Unified (system functions and the JavaScript object model), the Openness API and more.
- **Token-efficient reading**: Pages come back as Markdown. `mode: "outline"` lists numbered headings with sizes, `section` returns only the chosen sections, `mode: "code"` returns only code blocks, and long pages are split into parts with the exact arguments for the next one. References are compact (`tia:<mapId>/<contentId>`).
- **No TIA Portal needed**: These tools need internet access only. Publications and tables of contents are cached in memory for 24 hours.
- Ported to C# from [siemens-docs-mcp](https://github.com/Czarnak/siemens-docs-mcp) (MIT). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

### 8. Online PLC Values (6 Tools)
- **Read a running PLC**: `plc_online_connect`, `plc_online_list_datablocks`, `plc_online_browse` and `plc_online_read_tags` read current values from a real S7-1200 or S7-1500 over S7CommPlus by symbolic name (`DB_Process.Tank.LevelPct`, `DB_IO.Valves[2]`), including optimized data blocks. No TIA Portal, Openness or PLC configuration change is needed.
- **Security**: projects from TIA Portal V17 or later use TLS (managed BouncyCastle, no OpenSSL needed); older projects use the legacy challenge login from [HarpoS7](https://github.com/bonk-dev/HarpoS7). The default `security_mode: "auto"` tries TLS first. A password is needed only if the CPU's protection level requires one for reading.
- **Status**: `plc_online_get_status` shows the CPU name, order number, firmware, project TIA version and RUN/STOP state.
- **Read-only by design**: the driver client is created with writes disabled, and there are no write or operating-state tools. One connection stays open across calls (`plc_online_disconnect` closes it).
- Uses [DotNetProjects.S7CommPlusDriver](https://github.com/dotnetprojects/S7CommPlusDriver) (LGPL-3.0, NuGet, separate DLL). It and HarpoS7 are community projects based on protocol analysis, not Siemens products. See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

### 9. Hardware Configuration, Networks & Project Backup (19 Tools)
- **Devices and modules**: Find complete type identifiers in the hardware catalog (`tia_find_module_types`), create stations from an order number or an installed GSDML (`tia_create_device`, `Devices.CreateWithItem`), list free slots (`tia_list_plug_locations`) and plug modules, GSD submodules or drive telegrams (`tia_plug_module`, `CanPlugNew` + `PlugNew`). Rename and delete devices or items (`tia_rename_hardware`, `tia_delete_hardware` with `confirm`).
- **PROFINET**: Create subnets (`tia_create_subnet`), connect interfaces (`tia_connect_to_subnet`), create the IO system on the controller (`tia_create_io_system`), assign IO devices (`tia_connect_to_io_system`), set IP address, router and PROFINET device name (`tia_set_network_node`), and review it all with `tia_list_network`.
- **IO addresses**: `tia_get_io_addresses` returns each item's start address and length (bits) so PLC tags can be wired to modules and drive telegrams.
- **CAx/AutomationML**: Export the project or one device as `.aml` (`tia_export_aml`) and import it back (`tia_import_aml`, preview by default, conflict option parking lot / retain / overwrite).
- **Backup to Git**: `tia_export_project_files` writes blocks (SimaticML and SCL), UDTs, tag tables, watch/force tables and the hardware AML to a fixed folder layout. Export timestamps are removed and AML element IDs are made stable, so an unchanged project gives an unchanged folder. With `block_format: "sd"` or `"both"`, blocks and UDTs are also written as SIMATIC SD (`.s7dcl`/`.s7res`) for readable diffs.
- **Archives**: `tia_archive_project` (`Project.Archive`, compressed `.zap21`) and `tia_retrieve_project` (`Projects.Retrieve`).
- **Cross references**: `tia_export_cross_references` writes the PLC cross-reference table of blocks and tags as JSONL.
- **Not possible through Openness V21**: installing GSD/GSDML files (do it in TIA Portal: *Options > Manage general station description files (GSD)*), Siemens Startdrive drives in CAx files, and downloading to devices (deliberately not offered).

### 10. Technology Objects (4 Tools)
- **List and read**: `tia_list_technology_objects` lists the PLC's *Technology objects* folder with type, version, DB number and folder. `tia_get_technology_object_parameters` reads parameters by their *Name in Openness* with value and CLR type.
- **Create**: `tia_create_technology_object` creates a technology object such as `PID_Temp`, `PID_Compact` or `PID_3Step` with an explicit version (for example `1.1` for PID_Temp on S7-1200). It fails without changes when a technology object, block or system block already has the name.
- **Set parameters**: `tia_set_technology_object_parameters` validates every value first, then writes them in order and reads each one back. It does not roll back earlier writes when a later one fails.
- Creating the object does not call it. Call it from a cyclic interrupt OB, for example with `tia_import_scl_block`.
- **Not verified against a live TIA Portal**: the real parameter names and types of each object version, and whether the writes persist after save.
### 11. PLC Download, Upload & Compare (6 Tools)
- `plc_list_download_targets` lists the connection paths TIA Portal offers; `plc_download` loads a PLC to a CPU or to S7-PLCSIM Advanced. Without `confirm: true` it only resolves the path. Stopping the CPU, reinitializing data, protection changes and trusting a TLS certificate each need their own flag; anything else is refused.
- `plc_compare_online` and `plc_compare` compare offline with online or two PLCs; `plc_go_offline` ends TIA Portal's online connection to a PLC (needed before SIMATIC SD calls; needs `confirm: true` because a CPU in HOLD goes to STOP); `plc_upload` loads a station from a CPU into the project.
- Fail-safe (F) programs cannot be loaded over Openness.

### 12. PLCSIM Advanced Instances (5 Tools)
- `plcsim_create_instance`, `plcsim_set_power`, `plcsim_delete_instance` manage virtual controllers; `plcsim_archive_storage` and `plcsim_retrieve_storage` save and restore snapshots of the instance storage.

### 13. Library Operations (8 Tools)
- `tia_list_library_content`, `tia_instantiate_library_type`, `tia_instantiate_master_copy`, `tia_library_update_check` and `tia_update_project_from_library` work with the project library and global libraries.
- `tia_export_library_type_sd`, `tia_create_library_type_from_sd` and `tia_delete_library_type` work with the project library only: export a type version as SIMATIC SD, create a type or a new version from SIMATIC SD (TIA Portal also creates the test instance in the PLC), and delete a type or version, or discard an in-work version.

### 14. PLC Tags, Watch & Force Tables (8 Tools)
- `tia_create_plc_tag`, `tia_update_plc_tag`, `tia_delete_plc_tag` edit PLC tags.
- `tia_list_watch_tables`, `tia_get_watch_table`, `tia_create_watch_table`, `tia_set_watch_table_rows`, `tia_delete_watch_table` read and edit watch tables and the force table offline. Modify and force values are only stored in the project; nothing is written to or forced on a CPU.

### 15. Safety & CPU Diagnostics, read-only (2 Tools)
- `tia_get_safety_info` reads F-signatures, runtime groups and safety settings of an F-CPU from the project. It does not log on, compile or load.
- `plc_online_get_diagnostics` reads operating state, cycle times, memory usage and active alarms of the CPU connected with `plc_online_connect`.

> [!IMPORTANT]
> `plc_online_get_diagnostics` does **not** use TIA Portal Openness. Like the other `plc_online_*` tools it talks S7CommPlus over TCP port 102 (S7CommPlusDriver). It needs a real CPU or S7-PLCSIM Advanced in a TCP/IP mode. An instance in PLCSIM (Softbus) mode cannot be reached, and the diagnostic buffer history is not available. Not verified against a CPU yet.

### 16. Software Units & Version Control Interface (9 Tools)
- `tia_list_software_units`, `tia_create_software_unit`, `tia_update_software_unit`, `tia_delete_software_unit` manage software units and their relations.
- `vci_list_workspaces`, `vci_create_workspace`, `vci_export_object`, `vci_synchronize`, `vci_delete_workspace` map blocks, PLC data types and tag tables to files in a VCI workspace and synchronize them. Watch tables are not supported by VCI.

### 17. Style Guide Checks (3 Tools)
- `tia_styleguide_list_rule_sets`, `tia_styleguide_load_rule_sets`, `tia_styleguide_run` check the program against rule sets.

> [!IMPORTANT]
> The style guide tools need the **TIA Portal Test Suite** option package and license. Without it they return a "not available" error. Not verified yet, because no Test Suite license was available.

### Transactions
- Project-changing tools run inside one TIA Portal transaction each (`"useTransactions": true` in the `tia` section of `config.json`, default on): one undo step, rollback on error.

---

## Figma to WinCC Unified Workflow

The MCP server enables an automated **Design-to-Industrial HMI** pipeline, transforming UI/UX designs into production-ready WinCC Unified V21 screens.

```mermaid
flowchart LR
    Figma["🎨 Figma Design<br/>(Frames, Tokens, SVGs)"] -->|Export JSON & Vectors| Ingestion["🤖 AI Agent Ingestion<br/>(Geometry & Token Mapping)"]
    Ingestion -->|hmi_create_screen & hmi_add_*| Creation["🖥️ WinCC Unified Screens<br/>(Widgets, Shapes, IO Fields)"]
    Creation -->|hmi_set_tag_dynamization| Dynamization["⚡ Range Dynamization<br/>(Multi-state Color Feedback)"]
    Dynamization -->|hmi_update_button_scripts| Scripting["📜 In-Place Scripting<br/>(Safe JavaScript Handlers)"]
    Scripting -->|hmi_compile| Compilation["✅ Unified Compiler<br/>(Zero Error Verification)"]
```

### Pipeline Stages:
1. **Design & Token Export (Figma)**:
   - Designers organize screens in Figma frames with layout grids (e.g. 1920x1080 or custom industrial aspect ratios).
   - Component tokens are exported (geometry: `x`, `y`, `width`, `height`; styles: background fill, borders, typography; vector graphics as SVGs).
2. **AI Agent Ingestion & Translation**:
   - The AI agent parses design coordinates and converts CSS/hex colors into WinCC Unified ARGB format (`#AARRGGBB` or `#RRGGBB`).
   - Figma visual elements map directly to native WinCC Unified primitives:
     - Text frames $\rightarrow$ `hmi_add_label` (with embedded HTML formatting).
     - Rectangles / Cards / Containers $\rightarrow$ `hmi_add_shape` (`Rectangle`).
     - Action elements $\rightarrow$ `hmi_add_button`.
     - Data displays & entry $\rightarrow$ `hmi_add_io_field` (bound to PLC tags).
3. **Screen Creation & Placement**:
   - Creates targeted screen: `hmi_create_screen` (e.g. `MainOperation`, `Diagnostics`).
   - Populates screen widgets with exact pixel coordinates.
4. **Range Dynamization & Color States**:
   - Binds visual attributes (such as background color) to PLC status tags using `hmi_set_tag_dynamization`.
   - Supports multi-level range mapping (e.g. `0..0: Stopped (#6C757D)`, `10..50: Running (#28A745)`, `99..99: Fault (#DC3545)`).
5. **In-Place Script Updates**:
   - Injects JavaScript event handlers via `hmi_update_button_scripts`.
   - Modifies existing buttons in-place without widget re-creation, preserving all coordinate bindings and visual stacking order.
6. **Unified Runtime Verification**:
   - Validates the resulting screen via `hmi_compile`, returning compilation diagnostics directly to the agent.

---

## Model-Based Engineering: UML & Architecture Ingestion

The MCP server accepts structured system models to synthesize hardware configuration, PLC User Data Types (UDTs), and state machine logic directly from engineering diagrams.

```mermaid
flowchart TD
    subgraph INPUT["📐 System Design Artifacts"]
        DrawIO["Draw.io (.drawio / .xml)<br/>Hardware & Sequence Flow"]
        PlantUML["PlantUML (.puml)<br/>Component & Class Diagrams"]
        Mermaid["Mermaid (.mmd / Markdown)<br/>Statecharts & Topologies"]
    end

    subgraph INGESTION["🔍 AI Model Ingestion & Verification"]
        HwParser["Topology Resolver<br/>CPU, Modules, Subnets, IP"]
        TypeParser["Data Model Resolver<br/>UDTs, Structs, Primitives"]
        StateParser["State Machine Resolver<br/>States, Transitions, Guards"]
    end

    subgraph TOOLS["⚙️ TIA Openness MCP Tools"]
        ToolHw["tia_list_devices<br/>tia_get_device_tree"]
        ToolType["tia_import_plc_type<br/>tia_get_tags"]
        ToolBlock["tia_import_block<br/>tia_compile"]
        ToolSim["plcsim_run_sequence<br/>plcsim_read_tags"]
    end

    INPUT --> INGESTION
    HwParser --> ToolHw
    TypeParser --> ToolType
    StateParser --> ToolBlock
    ToolBlock --> ToolSim
```

### 1. Hardware Topology Ingestion (Component / Deployment Diagrams)
The server expects architecture diagrams detailing:
- **Controller Module**: Family, CPU catalog number (e.g. `CPU 1511TF-1 PN`, `6ES7 511-1TK01-0AB0`), firmware version.
- **Network Interfaces**: PROFINET / Industrial Ethernet subnets, station names, IP addresses, and subnet masks.
- **Distributed I/O**: Rack/slot assignments, I/O module order numbers (e.g. digital inputs, analog outputs, motion modules).

#### Expected Ingestion Format (Example: PlantUML Component Diagram):
```plantuml
@startuml
package "PROFINET Network (192.168.0.0/24)" {
  [CPU 1511TF-1 PN\n192.168.0.101] as PLC
  [ET 200SP Interface Module\n192.168.0.110] as RIO_1
  [WinCC Unified PC Runtime\n192.168.0.120] as HMI
}
PLC <--> RIO_1 : PROFINET IO
PLC <--> HMI : S7 Communication (102/TCP)
@enduml
```

### 2. Data Types & UDTs Ingestion (Class / Structure Diagrams)
For software data models, the server expects structured types specifying field names, primitive or composite data types, default initial values, and engineering comments.

#### Expected Ingestion Format (Example: Draw.io / PlantUML Class Diagram):
```plantuml
@startuml
class "type_MotorStatus" as UDT1 <<UDT>> {
  + isReady : Bool = FALSE
  + isRunning : Bool = FALSE
  + isFaulted : Bool = FALSE
  + actualSpeedRpm : Real = 0.0
  + motorCurrentAmps : Real = 0.0
}

class "type_SequenceConfig" as UDT2 <<UDT>> {
  + sequenceId : String[32] = 'SEQ_01'
  + targetUnits : DInt = 100
  + processTimeout : Time = T#30s
  + targetSpeed : Real = 1200.0
}
@enduml
```
*The agent translates these structures directly into SimaticML XML definitions and invokes `tia_import_plc_type`.*

### 3. State Machines & Sequences Ingestion (Statechart Diagrams)
To generate deterministic sequence blocks, provide a statechart defining:
- **States & Step Numbers**: Explicit integer indexing (e.g. `0: IDLE`, `10: INFEED`, `20: PROCESSING`, `30: OUTFEED`, `99: FAULT`).
- **Guards & Conditions**: Explicit boolean conditions or sensor thresholds required to transition.
- **Actions**: Outputs activated in each state.
- **Timeouts & Abort Paths**: Maximum duration per state before triggering alarm/recovery.

#### Expected Ingestion Format (Example: Mermaid Statechart):
```mermaid
stateDiagram-v2
    [*] --> Step0_Idle
    Step0_Idle --> Step10_Infeed: Cmd_Start AND NOT Fault
    Step10_Infeed --> Step20_Processing: InfeedSensor = TRUE
    Step20_Processing --> Step30_Outfeed: ProcessTimer.Q = TRUE
    Step30_Outfeed --> Step0_Idle: OutfeedDone = TRUE
    Step10_Infeed --> Step99_Fault: Timeout > 15s OR EStop
    Step20_Processing --> Step99_Fault: AlarmActive
    Step99_Fault --> Step0_Idle: Cmd_Reset AND SensorsClear
```
*The agent generates structured IEC 61131-3 SCL `CASE currentStep OF ... END_CASE;` logic, imports it via `tia_import_block`, compiles via `tia_compile`, and validates execution live in S7-PLCSIM Advanced via `plcsim_run_sequence`.*

---

## Complete Tools Reference Dictionary (195 Tools)

| # | Tool Name | Category | Primary Parameters | Description |
|:---:|:---|:---:|:---|:---|
| 1 | `tia_get_status` | Connection | *(none)* | Live connection status, attached PID, and open project metadata. |
| 2 | `tia_list_processes` | Connection | *(none)* | Enumerate all running TIA Portal instances. |
| 3 | `tia_connect` | Connection | `process_id` (opt) | Attach to a running TIA Portal instance. |
| 4 | `tia_disconnect` | Connection | *(none)* | Detach from active TIA Portal instance. |
| 5 | `tia_get_project_info` | Connection | *(none)* | Project metadata (author, path, modified timestamp). |
| 6 | `tia_open_project` | Connection | `project_path`, `with_gui` | Open a `.ap21` or `.ap20` project file. |
| 7 | `tia_save_project` | Connection | *(none)* | Save modifications to open project. |
| 8 | `tia_close_project` | Connection | *(none)* | Close current project. |
| 9 | `tia_list_devices` | Hardware | *(none)* | List all physical and logical devices. |
| 10 | `tia_get_device_tree` | Hardware | `device_name` | Inspect device slots, modules, and subnets. |
| 11 | `tia_list_plcs` | PLC Logic | *(none)* | Summary of all PLCs and software counts. |
| 12 | `tia_list_blocks` | PLC Logic | `plc_name`, `block_type`, `folder` | Enumerate OB, FB, FC, and DB blocks with language & status. |
| 13 | `tia_get_block_code` | PLC Logic | `block_name`, `plc_name`, `format`, `include_xml`, `with_dependencies` | Generated source text for SCL/STL/DB blocks and UDTs, or SIMATIC SD with `format: "sd"`; SimaticML for other languages or with `format: "xml"`. |
| 14 | `tia_import_block` | PLC Logic | `xml_content` or `file_path`, `plc_name`, `overwrite` | Import or update block logic via SimaticML XML; warns about suspicious OB cycle settings. |
| 14a | `tia_import_scl_block` | PLC Logic | `scl_code` or `file_path`, `plc_name`, `folder`, `backup`, `compile_after_import`, `open_after_import` | Import a complete SCL block; replacement uses backup/delete/reimport with restore on import failure. |
| 14b | `tia_import_sd_block` | PLC Logic | `s7dcl_content` or `file_path`, `s7res_content`, `plc_name`, `folder`, `allow_ob`, `inactive_cultures`, `dry_run` | Import or replace one block or UDT from SIMATIC SD (`.s7dcl`/`.s7res`) in a project transaction; refuses fail-safe and know-how protected objects and, without `allow_ob`, OBs. |
| 15 | `tia_delete_block` | PLC Logic | `block_name`, `plc_name` | Delete a PLC program block; points to `tia_delete_plc_type` for a UDT name. |
| 16 | `tia_list_plc_types` | Data Types | `plc_name` | List all User Data Types (UDTs). |
| 17 | `tia_get_plc_type` | Data Types | `type_name`, `plc_name` | Export UDT definition as SimaticML XML. |
| 18 | `tia_import_plc_type` | Data Types | `xml_content` or `file_path`, `plc_name`, `overwrite` | Import or update a UDT definition. |
| 19 | `tia_compile` | Compilation | `plc_name`, `type_name` | Compile PLC software & return error diagnostic log; `UpToDate` and `Note` when nothing was compiled. With `type_name`, compile one PLC data type only. |
| 20 | `hmi_list_targets` | HMI Runtime | *(none)* | List all HMI software instances (e.g. `PC-System_1/HMI_RT_1`). |
| 21 | `hmi_list_screens` | HMI Screen | `target_name` (opt) | List all screens with resolution and item counts. |
| 22 | `hmi_create_screen` | HMI Screen | `screen_name`, `width`, `height` | Create a new WinCC Unified screen. |
| 23 | `hmi_delete_screen` | HMI Screen | `screen_name` | Delete a screen from HMI software. |
| 24 | `hmi_get_screen_items` | HMI Screen | `screen_name` | Retrieve all screen widgets, coordinates, and scripts. |
| 25 | `hmi_delete_screen_items` | HMI Screen | `screen_name`, `item_names`, `prefix` | Delete specific screen widgets. |
| 26 | `hmi_add_label` | HMI Widget | `screen_name`, `name`, `text`, `left`, `top` | Add HTML-formatted text label with typography controls. |
| 27 | `hmi_add_button` | HMI Widget | `screen_name`, `name`, `text`, `script` | Add pushbutton with OnClick JavaScript script. |
| 28 | `hmi_add_toggle_switch` | HMI Widget | `screen_name`, `name`, `off_text`, `on_text`, `process_tag` | Add a two-state toggle bound to `IsAlternateState`. |
| 29 | `hmi_add_shape` | HMI Widget | `screen_name`, `type`, `width`, `height` | Add rectangle or circle with border and fill styling. |
| 30 | `hmi_add_io_field` | HMI Widget | `screen_name`, `name`, `process_tag`, `output_format` | Add numeric/string Input-Output field bound to tag. |
| 31 | `hmi_set_tag_dynamization`| HMI Logic | `screen_name`, `item_name`, `property_name`, `tag_name`, `condition_type`, `ranges` | Bind property (e.g. `BackColor`) to tag using Range or Singlebit entries; an existing Singlebit table is updated in place. |
| 32 | `hmi_update_dynamization_entry` | HMI Logic | `screen_name`, `item_name`, `property_name`, `entry_index` | Update selected mapping-entry values or flashing settings in place. |
| 33 | `hmi_update_button_scripts`| HMI Logic | `screen_name`, `button_name`, `script` | Update existing button scripts **in-place** with JS validation. |
| 34 | `hmi_list_tag_tables` | HMI Tags | `target_name` (opt) | List HMI tag tables. |
| 35 | `hmi_list_tags` | HMI Tags | `table_name` | List HMI tags with data types and connection bindings. |
| 36 | `hmi_create_tag` | HMI Tags | `table_name`, `tag_name`, `connection` | Create HMI tag mapped to PLC address. |
| 37 | `hmi_create_discrete_alarm` | HMI Alarms | `alarm_name`, `alarm_class`, `raised_state_tag`, `text` | Create a discrete alarm from an existing HMI trigger tag. |
| 38 | `hmi_update_tag_acquisition_cycles` | HMI Tags | `tags` | Configure acquisition cycle rate (e.g. 100ms, 1s). |
| 39 | `hmi_set_tag_range` | HMI Tags | `table_name`, `tag_name`, `min`, `max` | Configure linear limits and scaling. |
| 40 | `hmi_create_data_log` | HMI Logging | `log_name`, `max_size_mb` | Create historical circular data log. |
| 41 | `hmi_assign_logging_tags` | HMI Logging | `log_name`, `tag_names` | Assign process tags to historical archive. |
| 42 | `hmi_list_connections` | HMI Comm | `device_name` (opt) | Enumerate all configured HMI communication links. |
| 43 | `hmi_create_connection` | HMI Comm | `connection_name`, `plc_device_name` | Create a communication link between HMI and PLC. |
| 44 | `hmi_delete_connection` | HMI Comm | `connection_name` | Remove an HMI communication link. |
| 45 | `hmi_list_text_lists` | HMI Text | `device_name` (opt) | Enumerate all text and graphic lists. |
| 46 | `hmi_create_text_list` | HMI Text | `name`, `list_type`, `entries` | Create value or range text list (e.g. status decoders). |
| 47 | `hmi_delete_text_list` | HMI Text | `name` | Remove a text list. |
| 48 | `hmi_export_text_lists` | HMI Text | `destination_folder`, `base_filename`| Export text lists to `.hmi.yml` files. |
| 49 | `hmi_compile` | Compilation | `target_name` (opt), `target_device` (alias) | Compile WinCC Unified runtime with diagnostics; the only HMI is selected automatically. |
| 50 | `tia_list_tag_tables` | PLC Tags | `plc_name` | List PLC tag tables. |
| 51 | `tia_get_tags` | PLC Tags | `table_name`, `plc_name` | Read PLC tags with `%I`, `%Q`, `%M` addresses. |
| 52 | `hmi_export_json` | HMI JSON | `output_directory` (optional), `compact`, `script_files`, `include_library`, `target_name` | Export hashed JSON and native faceplate/SVG library definitions; omit destination for remote transfer. |
| 53 | `hmi_import_json` | HMI JSON | `input_directory` or `transfer_id`, `prune_items`, `dry_run`, `verify_hashes`, `target_name` | Validate and transactionally import HMI JSON; compile without saving. Missing keys keep existing sections; `zOrder` check. |
| 54 | `hmi_patch_json` | HMI JSON | `file_path`, `dry_run`, `target_name` | Apply a guarded JSON patch to Unified HMI objects (`expectTag` guard, unknown fields reported). |
| 55 | `tia_testsuite_list_tests`| TestSuite | `plc_name` | List configured Siemens TestSuite test cases. |
| 56 | `tia_testsuite_load_test`| TestSuite | `file_path` | Import or reload `.tat` rule file with override. |
| 57 | `plcsim_list_instances` | Simulation | *(none)* | List S7-PLCSIM Advanced instances with runtime and API diagnosis (object result). |
| 58 | `plcsim_connect` | Simulation | `instance_name` (default `"PLC_1"`) | Connect to S7-PLCSIM Advanced and cache symbolic tags. |
| 59 | `plcsim_disconnect` | Simulation | *(none)* | Detach from active PLCSIM instance. |
| 60 | `plcsim_get_status` | Simulation | *(none)* | Real-time status (Run/Stop, scale factor, tag counts). |
| 61 | `plcsim_set_operating_state` | Simulation | `state` (`"Run"`, `"Stop"`, `"MemoryReset"`) | Switch virtual controller operating state. |
| 62 | `plcsim_set_scale_factor` | Simulation | `scale_factor` (e.g. `2.0`) | Scale simulation clock to speed up execution. |
| 63 | `plcsim_read_tag` | Live I/O | `tag_name` | Read live DB, I, Q, or M variable by symbolic name. |
| 64 | `plcsim_write_tag` | Live I/O | `tag_name`, `value` | Write live value to variable in virtual PLC memory. |
| 65 | `plcsim_read_tags` | Live I/O | `tag_names` | Bulk read multiple variables in a single call. |
| 66 | `plcsim_write_tags` | Live I/O | `tags` (key-value object) | Bulk write multiple variables in a single call. |
| 67 | `plcsim_run_sequence` | Verification | `start_command_tag`, `step_number_tag`, `done_tag`, ... | Universal automated sequence testing for any state machine. |
| 68 | `plcsim_run_mixing_sequence`| Verification | Recipe parameters, `scale_factor` | Automated multi-parameter batch testing runner. |
| 69 | `hmi_render_json` | HMI Preview | `input_directory`, `output_directory`, `screen_name`, `language`, `scale` | Offline PNGs, numbered overlays, and layout reports with nested screens. |
| 70 | `hmi_read_export_file` | HMI JSON | `transfer_id`, `relative_path`, `offset`, `chunk_bytes` | Fetch a staged export file in bounded Base64 chunks. |
| 71 | `hmi_begin_import` | HMI JSON | *(none)* | Create a staged remote HMI JSON import. |
| 72 | `hmi_upload_import_file` | HMI JSON | `transfer_id`, `relative_path`, `content_base64`, `offset`, `total_bytes` | Upload a file in bounded sequential Base64 chunks. |
| 73 | `hmi_get_screen_item` | HMI Screen | `screen_name`, `item_name` | Read all supported properties, event scripts, and full dynamization state for one item. |
| 74 | `hmi_update_screen_item` | HMI Screen | `screen_name`, `item_name`, `item_properties` | Update allowlisted item properties (also `Enabled`, `Text`, `Font`, `Screen`, alignment, `OutputFormat`) in place and verify readback. |
| 75 | `hmi_read_event_scripts` | HMI Logic | `screen_name`, `item_name` (opt) | Read screen or item event scripts and supported event names. |
| 76 | `hmi_set_event_script` | HMI Logic | `screen_name`, `event_type`, `script`, `item_name` (opt) | Create or update one screen/item event script in place. |
| 77 | `hmi_set_expression_dynamization` | HMI Logic | `screen_name`, `item_name`, `property_name`, `expression`, `result_type` | Set an expression formula while preserving existing mappings and other dynamizations. |
| 78 | `hmi_get_js_type_definitions` | HMI Logic | *(none)* | Return the server-bundled, documented subset of WinCC Unified JavaScript declarations. |
| 79 | `hmi_set_expression_dynamization_entries` | HMI Logic | `screen_name`, `item_name`, `property_name`, `entries` | Replace ordered condition/value rows for one expression dynamization. |
| 80 | `tia_import_scl_block` | PLC Import | `scl_code` or `file_path`, `plc_name`, `folder`, `backup`, `compile_after_import`, `open_after_import` | Import a complete SCL block with backup/restore behavior for same-name blocks. |
| 81 | `hmi_delete_dynamization` | HMI Logic | `screen_name`, `item_name`, `property_name`, `target_name` | Delete one property dynamization in place without replacing the item. |
| 82 | `tia_get_block_info` | PLC Discovery | `block_name`, `plc_name`, `group_path` | Read exact block identity and verified metadata without fabricating IDs or revisions. |
| 83 | `tia_get_block_attributes` | PLC Discovery | `block_name`, `plc_name`, `group_path` | Read supported consistency/protection attributes, and OB cycle attributes, with per-attribute status. |
| 84 | `tia_get_tag_table_info` | PLC Discovery | `table_name`, `plc_name`, `group_path` | Read exact table scope and contained-tag count. |
| 85 | `tia_get_type_info` | PLC Discovery | `type_name`, `plc_name`, `group_path` | Read exact PLC type identity and verified consistency metadata. |
| 86 | `tia_get_type_attributes` | PLC Discovery | `type_name`, `plc_name`, `group_path` | Read the verified PLC type consistency attribute. |
| 87 | `tia_list_global_libraries` | Library Discovery | `name_filter`, `offset`, `page_size` | List accessible global-library metadata with bounded paging. |
| 88 | `tia_search_project_library_types` | Library Discovery | `project_path`, `query`, `offset`, `page_size` | Search project-library types within one exact open project. |
| 89 | `tia_list_project_faceplates` | Library Discovery | `project_path`, `name_filter`, `offset`, `page_size` | List faceplate library types visible in the selected project library. |
| 90 | `tia_list_project_text_categories` | Project Text | `project_path`, `query`, `offset`, `page_size` | List project text category identifiers and names. |
| 91 | `tia_download_project_texts` | Project Text | `project_path`, `destination_file_path`, `primary_culture`, `reference_culture` | Export to a new file without overwriting existing output. |
| 92 | `hmi_list_screen_groups` | HMI Discovery | `target_name` | List the selected HMI's nested screen groups and direct screen counts. |
| 93 | `hmi_list_graphic_lists` | HMI Discovery | `target_name` | List graphic-list names without claiming entry or asset coverage. |
| 94 | `tia_create_plc_tag_table` | PLC Mutation | `table_name`, `plc_name`, `group_path` | Create a tag table in an exact PLC group without overwriting. |
| 95 | `tia_create_tagtable_group` | PLC Mutation | `group_name`, `plc_name`, `parent_group_path` | Create a tag-table group at an exact path. |
| 96 | `tia_create_user_constant` | PLC Mutation | `table_name`, `constant_name`, `data_type`, `value` | Create a validated supported user constant. |
| 97 | `tia_update_user_constant` | PLC Mutation | `table_name`, `constant_name`, `value` | Update only an existing user constant's value. |
| 98 | `tia_create_project` | Project Mutation | `destination_location`, `project_name` | Create a project in an existing empty directory. |
| 99 | `hmi_create_screen_group` | HMI Mutation | `group_name`, `parent_group_path`, `on_conflict` | Create a screen group with fail-on-conflict behavior. |
| 100 | `hmi_create_screen_under_group` | HMI Mutation | `parent_group_path`, `screen_name`, `on_conflict` | Create a screen inside an existing group. |
| 101 | `hmi_rename_screen` | HMI Mutation | `screen_name`, `group_path`, `new_name`, `on_conflict` | Rename a screen in place. |
| 102 | `hmi_rename_screen_group` | HMI Mutation | `group_path`, `new_name`, `on_conflict` | Rename a screen group in place. |
| 103 | `hmi_rename_tag_table` | HMI Mutation | `table_name`, `new_name`, `on_conflict` | Rename an HMI tag table in place and verify its tag set. |
| 104 | `tia_get_plc_tag_info` | PLC Read | `tag_name`, `table_name`, `plc_name`, `group_path` | Read exact tag type, address, comment, and table scope. |
| 105 | `tia_read_user_constant` | PLC Read | `constant_name`, `plc_name`, `table_name`, `group_path` | Read a constant's type and literal, rejecting ambiguous matches. |
| 106 | `tia_create_block_group` | PLC Mutation | `group_name`, `plc_name`, `parent_group_path` | Create a block group under an exact parent path. |
| 107 | `tia_get_tag_table_attributes` | PLC Read | `table_name`, `plc_name`, `group_path` | Read API-reported tag-table attributes and values. |
| 108 | `hmi_create_navigation_button` | HMI Mutation | `target_name`, `screen_name`, `item_name`, `text`, `destination_screen`, `left`, `top`, `width`, `height`, `on_conflict` | Create a button with an explicit screen-navigation action. |
| 109 | `tia_get_library_type_instances` | Library Read | `project_path`, `plc_name`, `library_type_id`, `version_id`, `source_library` | List instances of an exact project-library type in one PLC scope. |
| 110 | `tia_get_db_member_attributes` | PLC Read | `db_name`, `member_name`, `plc_name`, `group_path` | Read V21-reported attributes for one direct global-DB member. |
| 111 | `docs_search` | Siemens Docs | `query`, `product`, `version`, `scope`, `limit`, `host`, `locale`, `reference_format` | Full-text search of the online Siemens documentation, optionally inside one publication or chapter. |
| 112 | `docs_read_page` | Siemens Docs | `url`, `mode`, `section`, `offset`, `max_chars`, `reference_format` | Read a documentation page as Markdown: whole, outline, chosen sections or code only. |
| 113 | `docs_get_toc` | Siemens Docs | `url`, `depth`, `reference_format` | Table of contents of a publication or of a chapter. |
| 114 | `docs_list_publications` | Siemens Docs | `title_contains`, `product`, `version`, `host`, `locale`, `reference_format` | List publications and the valid product and version filter values. |
| 115 | `plc_online_connect` | PLC Online | `address`, `password`, `username`, `timeout_ms`, `security_mode` | Open a read-only S7CommPlus connection (TLS or legacy login) to a real S7-1200/S7-1500. |
| 116 | `plc_online_get_status` | PLC Online | *(none)* | Connection state, security mode, CPU identity and firmware, RUN/STOP, last error. |
| 117 | `plc_online_disconnect` | PLC Online | *(none)* | Close the online PLC connection. |
| 118 | `plc_online_list_datablocks` | PLC Online | *(none)* | Data block numbers and names read from the PLC. |
| 119 | `plc_online_browse` | PLC Online | `filter`, `offset`, `limit`, `refresh` | Variable names, data types and array bounds (DBs, inputs, outputs, memory), cached. |
| 120 | `plc_online_read_tags` | PLC Online | `tags` | Current values, types and quality by symbolic name (max 200 per call). |
| 121 | `tia_find_module_types` | Hardware | `partial_type_identifier` | Catalog lookup of complete type identifiers and container types. |
| 122 | `tia_create_device` | Hardware | `type_identifier`, `device_item_name`, `device_name`, `dry_run` | Create a station from an order number or installed GSDML (`CreateWithItem`). |
| 123 | `tia_list_plug_locations` | Hardware | `device_name`, `item_path` | Free slots and plugged items of a device or item. |
| 124 | `tia_plug_module` | Hardware | `device_name`, `parent_item_path`, `type_identifier`, `name`, `position_number`, `dry_run` | Plug a module, GSD submodule or telegram (`CanPlugNew` + `PlugNew`). |
| 125 | `tia_delete_hardware` | Hardware | `device_name`, `item_path`, `confirm` | Delete a device or item; preview unless `confirm=true`. |
| 126 | `tia_rename_hardware` | Hardware | `device_name`, `item_path`, `new_name` | Rename a device or device item. |
| 127 | `tia_get_io_addresses` | Hardware | `device_name` | IO start addresses and lengths (bits) of device items. |
| 128 | `tia_list_network` | Network | `device_name` | Subnets, IO systems, interfaces, IP addresses and PROFINET names. |
| 129 | `tia_create_subnet` | Network | `subnet_name`, `type_identifier` | Create a subnet (default Ethernet/PROFINET). |
| 130 | `tia_connect_to_subnet` | Network | `device_name`, `interface_path`, `subnet_name` | Connect an interface node to a subnet. |
| 131 | `tia_create_io_system` | Network | `device_name`, `interface_path`, `io_system_name` | Create a PROFINET IO system on a controller interface. |
| 132 | `tia_connect_to_io_system` | Network | `device_name`, `interface_path`, `io_system_name` | Assign an IO device to an IO system. |
| 133 | `tia_set_network_node` | Network | `device_name`, `ip_address`, `subnet_mask`, `router_address`, `pn_device_name` | Set IP address, router and PROFINET device name. |
| 134 | `tia_export_aml` | Backup | `output_path`, `device_name`, `overwrite` | Export project or device hardware as AutomationML. |
| 135 | `tia_import_aml` | Backup | `aml_path`, `conflict_option`, `dry_run` | Import hardware from AutomationML; preview by default. |
| 136 | `tia_export_project_files` | Backup | `output_directory`, `plc_name`, `include_hardware`, `include_scl`, `block_format`, `remove_stale` | Deterministic export of blocks, UDTs, tags, watch tables and AML for Git; blocks and UDTs as SimaticML, SIMATIC SD or both. |
| 137 | `tia_archive_project` | Backup | `target_directory`, `file_name`, `mode`, `save_first` | Archive the saved project as `.zap21`. |
| 138 | `tia_retrieve_project` | Backup | `archive_path`, `target_directory`, `close_current` | Retrieve and open a `.zap21` archive. |
| 139 | `tia_export_cross_references` | Backup | `output_path`, `plc_name`, `object_names`, `filter`, `include_tags` | PLC cross-reference table as JSONL. |
| 140 | `hmi_create_tag_table` | HMI Mutation | `table_name`, `on_conflict`, `target_name` | Create an HMI tag table without overwriting an existing one. |
| 141 | `hmi_delete_tag` | HMI Mutation | `tag_name`, `table_name`, `target_name`, `on_referenced`, `dry_run` | Delete one HMI tag after a reference scan; a referenced tag is kept by default. |
| 142 | `hmi_rename_tag` | HMI Mutation | `tag_name`, `new_name`, `on_conflict`, `table_name`, `target_name`, `script_references`, `dry_run` | Rename one HMI tag in place and read back the references found before. |
| 143 | `hmi_get_runtime_settings` | HMI Runtime | `target_name` | Read the WinCC Unified Runtime settings, including the start screen. |
| 144 | `hmi_set_start_screen` | HMI Runtime | `screen_name`, `on_conflict`, `expected_current_start_screen`, `target_name` | Set the Runtime start screen in place, with read-back and validation. |
| 145 | `tia_delete_plc_type` | Data Types | `type_name`, `plc_name`, `group_path` | Delete one PLC data type (UDT); TIA Portal decides whether it is allowed. |
| 146 | `tia_rename_plc_type` | Data Types | `type_name`, `new_name`, `plc_name`, `group_path`, `on_conflict` | Rename a UDT in place, with read-back. |
| 147 | `tia_rename_block` | PLC Logic | `block_name`, `new_name`, `plc_name`, `group_path`, `on_conflict` | Rename an OB/FB/FC/DB in place; the block number is kept. |
| 148 | `tia_set_block_attribute` | PLC Logic | `block_name`, `attribute_name`, `value`, `unit`, `expected_current_value`, `plc_name`, `group_path` | Set `CyclicTime`, `PhaseOffset` or `PriorityNumber` of an OB in place, with read-back. |
| 149 | `tia_get_compile_state` | Compilation | `plc_name`, `group_path`, `only_inconsistent`, `include_types` | Consistency and compile dates of blocks and UDTs, without compiling. |
| 150 | `tia_list_technology_objects` | Technology Objects | `plc_name` | Technology objects with type, version, DB number and folder. |
| 151 | `tia_get_technology_object_parameters` | Technology Objects | `name`, `filter`, `plc_name` | Parameter names, values and CLR types of one technology object. |
| 152 | `tia_create_technology_object` | Technology Objects | `type`, `name`, `version`, `plc_name` | Create a technology object (e.g. `PID_Temp` 1.1); fails on a name collision. |
| 153 | `tia_set_technology_object_parameters` | Technology Objects | `name`, `parameters`, `plc_name` | Validate, write and read back technology-object parameters. |
| 154 | `plc_list_download_targets` | PLC Download | `plc_name` | Connection modes, PG/PC interfaces and target interfaces TIA offers for downloading a PLC. |
| 155 | `plc_download` | PLC Download | `plc_name`, `pc_interface`, `download_mode`, `confirm`, `allow_stop`, `allow_reinitialize`, … | Compile and download a PLC to the CPU or PLCSIM Advanced; risky load-preview answers need explicit flags. |
| 156 | `plc_compare_online` | PLC Download | `plc_name`, `pc_interface`, `keep_online`, `include_identical` | Compare the project software with the CPU (online/offline comparison); the CPU is only read. |
| 156b | `plc_go_offline` | PLC Download | `plc_name`, `confirm` | End TIA Portal's online connection to a PLC, like "Go offline"; nothing is written to the CPU, but a CPU in HOLD goes to STOP, so it needs `confirm: true`. Needed before SIMATIC SD calls. |
| 157 | `plc_compare` | PLC Download | `plc_name`, `compare_with`, `other_plc_name`, `scope` | Compare a PLC offline with another PLC (software or hardware) or the project library. |
| 158 | `plc_upload` | PLC Download | `pc_interface`, `address`, `access_password` | Upload a CPU into the project as a new station; lists the connection paths without `pc_interface`. |
| 159 | `plcsim_create_instance` | PLCSIM Instances | `instance_name`, `cpu_type`, `power_on` | Register a new S7-PLCSIM Advanced instance and power it on. |
| 160 | `plcsim_set_power` | PLCSIM Instances | `instance_name`, `state` | Power an instance on or off. |
| 161 | `plcsim_delete_instance` | PLCSIM Instances | `instance_name`, `power_off`, `delete_storage`, `confirm` | Unregister an instance, optionally with its storage. |
| 162 | `plcsim_archive_storage` | PLCSIM Instances | `instance_name`, `file_path`, `allow_power_cycle` | Save the virtual memory card as a snapshot file. |
| 163 | `plcsim_retrieve_storage` | PLCSIM Instances | `instance_name`, `file_path`, `allow_power_cycle` | Restore the virtual memory card from a snapshot file. |
| 164 | `tia_list_library_content` | Library | `library`, `kind`, `query` | List types (IDs, versions) and master copies of the project library or a global library. |
| 165 | `tia_instantiate_library_type` | Library | `library`, `plc_name`, `type_id`, `version`, `group_path` | Create an FB/FC or PLC data type instance from a released library type version. |
| 166 | `tia_instantiate_master_copy` | Library | `library`, `master_copy_path`, `target`, `plc_name`, `group_path` | Create a block, type, tag table, group, device or module from a master copy. |
| 167 | `tia_library_update_check` | Library | `library`, `include_up_to_date` | Preview which instances are out of date compared with the library. |
| 168 | `tia_update_project_from_library` | Library | `library`, `plc_names`, `type_ids`, `folder_path`, `confirm` | Update instances to the latest released versions. |
| 169 | `tia_create_plc_tag` | PLC Tags | `table_name`, `tag_name`, `data_type`, `logical_address` | Create a PLC tag in a tag table. |
| 170 | `tia_update_plc_tag` | PLC Tags | `tag_name`, `new_name`, `data_type`, `logical_address`, `comment` | Change name, type, address, comment or access flags of a PLC tag. |
| 171 | `tia_delete_plc_tag` | PLC Tags | `tag_name`, `table_name`, `confirm` | Delete a PLC tag. |
| 172 | `tia_list_watch_tables` | Watch Tables | `plc_name` | List watch tables and the force table with row counts. |
| 173 | `tia_get_watch_table` | Watch Tables | `kind`, `table_name`, `group_path` | Read the rows of a watch or force table. |
| 174 | `tia_create_watch_table` | Watch Tables | `table_name`, `rows`, `group_path` | Create a watch table with rows (nothing is written to a CPU). |
| 175 | `tia_set_watch_table_rows` | Watch Tables | `kind`, `table_name`, `rows`, `mode` | Replace or extend the rows of a watch or force table (nothing is forced). |
| 176 | `tia_delete_watch_table` | Watch Tables | `table_name`, `confirm` | Delete a watch table. |
| 177 | `tia_get_safety_info` | Safety | `plc_name`, `include_blocks` | Read-only F-signatures, runtime groups and safety settings. |
| 178 | `plc_online_get_diagnostics` | Online PLC | `include_alarms`, `include_memory`, `max_alarms` | Read-only CPU state, cycle time, memory and active alarms. S7CommPlus over TCP/IP, not Openness; not for PLCSIM (Softbus) mode. |
| 179 | `tia_list_software_units` | Software Units | `plc_name`, `include_content` | List software units and safety units. |
| 180 | `tia_create_software_unit` | Software Units | `name`, `namespace`, `author` | Create a software unit. |
| 181 | `tia_update_software_unit` | Software Units | `name`, `new_name`, `add_relations`, `remove_relations` | Change a software unit and its relations. |
| 182 | `tia_delete_software_unit` | Software Units | `name`, `confirm` | Delete a software unit with its content. |
| 183 | `vci_list_workspaces` | VCI | `include_status` | List VCI workspaces and the state of mapped objects. |
| 184 | `vci_create_workspace` | VCI | `name`, `root_path` | Create a VCI workspace. |
| 185 | `vci_export_object` | VCI | `object_kind`, `object_name`, `workspace`, `relative_folder` | Map an object to a file in a VCI workspace and write it. |
| 186 | `vci_synchronize` | VCI | `direction`, `objects`, `confirm` | Synchronize differing mapped objects in one direction. |
| 187 | `vci_delete_workspace` | VCI | `name`, `confirm` | Delete a VCI workspace with its mappings. |
| 188 | `tia_styleguide_list_rule_sets` | Style Guide | *(none)* | List style guide rule sets of the Test Suite (needs the Test Suite license). |
| 189 | `tia_styleguide_load_rule_sets` | Style Guide | `file_path`, `overwrite` | Load rule sets from a rule set file (needs the Test Suite license). |
| 190 | `tia_styleguide_run` | Style Guide | `rule_sets`, `only_problems` | Check the program against style guide rule sets (needs the Test Suite license). |
| 191 | `tia_export_library_type_sd` | Library | `type_id` or `type_name`, `version`, `output_directory`, `include_version_info` | Export a project-library type version as SIMATIC SD (`.s7dcl`, `.s7res`, optional `.libinfo`/`.libint`). |
| 192 | `tia_create_library_type_from_sd` | Library | `mode`, `s7dcl_content` or `directory` + `file_name`, `type_name`, `plc_name`, `group_path`, `override`, `release` | Create a project-library type or a new version from SIMATIC SD; TIA Portal creates the in-work test instance in the PLC. |
| 193 | `tia_delete_library_type` | Library | `type_id` or `type_name`, `version`, `delete_test_instance`, `dry_run` | Delete a project-library type or version, or discard an in-work version; refused while instances use it. |

---

## Universal Sequence Testing & Verification Workflow

The MCP server provides automated online sequence validation against S7-PLCSIM Advanced controllers. The tool `plcsim_run_sequence` applies to **any industrial sequence** (assembly lines, batch processing, packaging machinery, pick-and-place, stamping, motion indexing).

### Tool Invocation Example:
```json
{
  "sequence_name": "AssemblyCycle_Stage1",
  "start_command_tag": "DB_Sequence.cmdStart",
  "reset_command_tag": "DB_Sequence.cmdReset",
  "step_number_tag": "DB_Sequence.currentStep",
  "step_name_tag": "DB_Sequence.currentStepName",
  "done_tag": "DB_Sequence.isDone",
  "fault_tag": "DB_Sequence.isFault",
  "idle_step": 0,
  "parameter_tags": {
    "DB_Sequence.config.targetSpeed": 1200.0,
    "DB_Sequence.config.targetCount": 50
  },
  "monitored_tags": [
    "DB_Sequence.actualSpeed",
    "DB_Sequence.currentCount",
    "DB_Sequence.motorCurrent"
  ],
  "scale_factor": 2.0,
  "timeout_seconds": 60
}
```

### Sample Automated Verification Report:
```markdown
# S7-PLCSIM Advanced Sequence Verification Report

> **Target Controller**: `PLC_1` (CPU: `CPU1511TF`, IP: `192.168.0.101`)  
> **Sequence Tested**: `AssemblyCycle_Stage1` | **Status**: ✅ **PASS**

| Phase / Step # | Step Name | Duration (s) | Monitored Tag Mean | Peak Value | Result |
|:---:|:---|:---:|:---:|:---:|:---:|
| Step 0 | `IDLE` | 0.20 s | 0.0 RPM | 0.0 A | ✅ PASS |
| Step 10 | `PREPARATION` | 1.85 s | 250.4 RPM | 4.2 A | ✅ PASS |
| Step 20 | `ACTIVE_PROCESSING`| 5.40 s | 1200.1 RPM | 11.8 A | ✅ PASS |
| Step 30 | `TRANSFER_COMPLETION`| 2.10 s | 120.0 RPM | 3.1 A | ✅ PASS |
| Step 0 | `IDLE` | -- | 0.0 RPM | 0.0 A | ✅ PASS |
```

---

## Getting Started

### 1. Prerequisites
- **Operating System**: Windows 10/11 x64 or Windows Server 2022.
- **Siemens TIA Portal**: V21 or V21.1 installed with Openness option enabled. V21.1 uses the V21 Openness API, so the same build runs on both; live tests so far ran on V21.0.
- **S7-PLCSIM Advanced**: V8.0 (required for live virtual controller I/O and sequence testing).
- **Runtime**: .NET Framework 4.8 (pre-installed on Windows 10/11).

### 2. Standalone Release (No Build Required)
A pre-compiled, self-contained release package is available directly in the [`release/`](release/) folder:
- **`release/TiaOpennessMcp.exe`**: Pre-built executable (.NET Framework 4.8 x64).
- **`release/config.json`**: Server configuration file.
- **`release/register-whitelist.ps1`**: PowerShell script to authorize Openness access.
- **Dependency DLLs**: All required runtime libraries bundled.

### 3. Building from Source (Optional)
If you wish to modify or build the server yourself:
```powershell
git clone https://github.com/dodup/TIA-MCP-Server.git
cd TIA-MCP-Server\src
dotnet build -c Release
```
Output binary: `src\bin\Release\net48\TiaOpennessMcp.exe`. Deploy the whole output folder: the online PLC tools
need the DLLs from the `DotNetProjects.S7CommPlusDriver` NuGet package next to the exe (`S7CommPlusDriver.dll`,
`HarpoS7*.dll`, `BouncyCastle.Cryptography.dll`, `zlib.net.dll`, `Microsoft.Extensions.Logging.Abstractions.dll`).

Run the online PLC tool checks (offline; `-Address` also runs read-only live tests against that PLC):
```powershell
.\scripts\Test-PlcOnline.ps1
.\scripts\Test-PlcOnline.ps1 -Address 192.168.0.10
```

From the repository root, validate generated MCP schemas without connecting to TIA Portal:
```powershell
.\scripts\Test-ToolSchemas.ps1 -ExecutablePath .\src\bin\Release\net48\TiaOpennessMcp.exe
```
This checks that every array parameter declares an `items` schema and that its item definition matches the checked-in schema. After updating the server binary, restart the MCP server/client connection to reload the tool definitions.

The Siemens-facing read tools have per-case plans for [PLC metadata](docs/plans/MCP_TOOL_TEST_PLAN_PLC.md), [PLC tag and constant reads](docs/plans/MCP_TOOL_TEST_PLAN_PLC_READS.md), [DB-member attributes](docs/plans/MCP_TOOL_TEST_PLAN_PLC_SLICE_READS.md), [tag-table attributes and block groups](docs/plans/MCP_TOOL_TEST_PLAN_PLC_GROUP_ATTRIBUTES.md), [library-type instances](docs/plans/MCP_TOOL_TEST_PLAN_LIBRARY_TYPE_INSTANCES.md), [project/library/text discovery](docs/plans/MCP_TOOL_TEST_PLAN_PROJECT.md), and [HMI discovery](docs/plans/MCP_TOOL_TEST_PLAN_HMI.md). Mutation tools have separate plans for [PLC mutations](docs/plans/MCP_TOOL_TEST_PLAN_PLC_MUTATIONS.md), [project creation](docs/plans/MCP_TOOL_TEST_PLAN_PROJECT_MUTATIONS.md), [PLC group operations](docs/plans/MCP_TOOL_TEST_PLAN_PLC_GROUP_ATTRIBUTES.md), [HMI structure](docs/plans/MCP_TOOL_TEST_PLAN_HMI_STRUCTURE.md), and [HMI navigation buttons](docs/plans/MCP_TOOL_TEST_PLAN_HMI_NAVIGATION.md). Project-text reads ([deferred read plan](docs/plans/MCP_TOOL_TEST_PLAN_READ_PROJECT_TEXTS.md)), PLC text-list discovery, library-type instantiation, and HMI template creation remain deferred with acceptance cases in their respective plans. Selected live checks were run; see the [live-test runbook](docs/MCP_TOOL_LIVE_TEST_RUNBOOK.md) for results and gaps.

For the ordered Windows server update, disposable-project test passes, safety
gates, and a copyable prompt for an MCP-connected test agent, see the
[live-test runbook](docs/MCP_TOOL_LIVE_TEST_RUNBOOK.md).

Run the Siemens documentation tool checks (offline, with a fake documentation site; `-Live` also queries `docs.tia.siemens.cloud`):
```powershell
.\scripts\Test-Docs.ps1
.\scripts\Test-Docs.ps1 -Live
```

Run HMI JSON regression checks after building (Debug by default):
```powershell
.\scripts\Test-HmiJson.ps1
.\scripts\Test-HmiRenderer.ps1
# Optional live tests: select the exact open project PID and target, and explicitly authorize temporary objects.
.\scripts\Test-HmiJson.ps1 -TiaProcessId 12345 -TargetName HMI_RT_1 -AllowRollbackTests
# Also authorize temporary native-library export/retrieval and rollback-only library copy tests:
.\scripts\Test-HmiJson.ps1 -TiaProcessId 12345 -TargetName HMI_RT_1 -AllowRollbackTests -AllowLibraryTests
```
The live tests clone item types, bindings/converters, and scripts into a temporary screen,
check container interface values and internal tags, and verify rollback. With
`-AllowLibraryTests`, they additionally verify native archive export/retrieval,
inventory/hash/path checks and library copy inside a project rollback transaction.
They never commit the test transaction or save the project.

Optional live test of `tia_create_library_type_from_sd` (only against a disposable project copy, with explicit approval):
```powershell
.\scripts\Test-LibrarySdTransactions.ps1 -TiaProcessId 12345 -ExpectedProjectPath C:\Copies\Project1\Project1.ap21 -PlcName PLC_1 -AllowRollbackTests
# Optional: a prepared in-work FB library type for the override rollback check.
.\scripts\Test-LibrarySdTransactions.ps1 -TiaProcessId 12345 -ExpectedProjectPath C:\Copies\Project1\Project1.ap21 -PlcName PLC_1 -OverrideTypeName ZZ_SDLIB_Override -AllowRollbackTests
```
It checks the attached PID and project path first, proves that an invalid `release_version` changes nothing (with and
without transactions), and creates a new type inside an outer transaction, observes type and test instance, and
rolls the transaction back. It never saves, downloads or deletes; without `-AllowRollbackTests` it does nothing.

Run the offline checks added with v2.14.0 (after building; none of them connects to TIA Portal or PLCSIM):
```powershell
.\scripts\Test-HmiToolBehaviors.ps1     # HMI tag delete/rename, item updates, text encoding, compile target, runtime settings
.\scripts\Test-PlcBlockTools.ps1        # UDT delete/rename, block rename, file_path sources, SCL backup decisions
.\scripts\Test-PlcMeta.ps1              # OB attributes, block source format, compile state
.\scripts\Test-TechnologyObjects.ps1    # technology object rules and parameter writes
.\scripts\Test-Runtime.ps1              # UTF-8 stdio/HTTP transport, SCL encoding, PLCSIM diagnosis
```
They use fakes, reflection on the V21 types and pure helper functions. They do not prove that the
Openness calls behave as expected in a live TIA Portal.

### 4. Siemens Openness Whitelist Authorization (One-Time Setup)
Siemens TIA Portal requires external applications accessing its Openness API to be registered in the Windows Registry with their file path and SHA-256 hash.

#### Option A: Automated PowerShell Whitelist (Run as Administrator)
```powershell
powershell -ExecutionPolicy Bypass -File .\release\register-whitelist.ps1
```

#### Option B: Direct CLI Registration (Run as Administrator)
```powershell
.\release\TiaOpennessMcp.exe --register-whitelist
```

#### Option C: Interactive Confirmation
On first connection, TIA Portal presents an interactive security dialog:
> *"A client application wants to access the TIA Portal. Allow access?"*  
Select **"Always allow this application"**.

---

## Connecting with AI Agents

The MCP server connects seamlessly with leading AI pair programming agents including **Google Antigravity**, **Claude Code**, **Claude Desktop**, and **Cursor**.

```mermaid
flowchart LR
    subgraph AGENT_UI["💻 AI Agent Software"]
        AGY["Google Antigravity<br/>(Advanced Agentic Coding)"]
        CC["Claude Code<br/>(Anthropic CLI)"]
        CD["Claude Desktop<br/>(Desktop App)"]
        CUR["Cursor / VS Code<br/>(Editor Extension)"]
    end

    subgraph PROTOCOL["⚡ MCP stdio Bridge"]
        STDIO["TiaOpennessMcp.exe --stdio"]
    end

    subgraph SIEMENS["🏭 Siemens Environment"]
        TIA["TIA Portal V21 (PID)"]
        SIM["S7-PLCSIM Advanced V8.0"]
    end

    AGY -->|JSON-RPC 2.0| STDIO
    CC -->|JSON-RPC 2.0| STDIO
    CD -->|JSON-RPC 2.0| STDIO
    CUR -->|JSON-RPC 2.0| STDIO
    STDIO --> TIA
    STDIO --> SIM
```

### 1. Google Antigravity Setup

Google Antigravity natively loads MCP servers and supports rich agent skills.

#### A. Configure MCP Server in `mcp_config.json`
Open or create your Antigravity MCP configuration file at:
`C:\Users\<username>\.gemini\config\mcp_config.json` (or `~/.gemini/config/mcp_config.json`):

```json
{
  "mcpServers": {
    "tia-portal-v21": {
      "command": "C:\\path\\to\\TIA-MCP-Server\\release\\TiaOpennessMcp.exe",
      "args": ["--stdio"]
    }
  }
}
```
*(Replace `C:\\path\\to\\TIA-MCP-Server\\release` with your actual absolute path using escaped backslashes `\\`)*.

#### B. Tool Schema Registration (Lazy Loading)
To enable Antigravity to lazy-load all 195 tools on demand, copy the JSON schemas from the repository's `schemas/` folder into your Antigravity MCP directory:
```powershell
New-Item -ItemType Directory -Path "$env:USERPROFILE\.gemini\antigravity\mcp\tia-portal-v21" -Force
Copy-Item -Path ".\schemas\*.json" -Destination "$env:USERPROFILE\.gemini\antigravity\mcp\tia-portal-v21\" -Force
```

#### C. Install Packaged Agent Skills
Copy the specialized skills from `.agents/skills/` into your active project workspace:
```powershell
Copy-Item -Path ".\.agents\skills\*" -Destination "C:\path\to\your\workspace\.agents\skills\" -Recurse -Force
```

#### D. Verify Connection
In your Antigravity chat, simply type:
> *"Check TIA Portal connection status and list open projects."*  
Antigravity will invoke `tia_get_status` and display the active TIA Portal instance, process ID, and loaded project.

---

### 2. Claude Code Setup (Anthropic CLI)

Claude Code supports adding MCP servers directly from the terminal or via project settings.

#### Option A: One-Command CLI Registration
In your terminal, run:
```powershell
claude mcp add tia-portal-v21 -- C:\path\to\TIA-MCP-Server\release\TiaOpennessMcp.exe --stdio
```

#### Option B: Project Configuration (`.claude.json`)
Create or edit `.claude.json` in your project root:
```json
{
  "mcpServers": {
    "tia-portal-v21": {
      "command": "C:\\path\\to\\TIA-MCP-Server\\release\\TiaOpennessMcp.exe",
      "args": ["--stdio"]
    }
  }
}
```

#### Verify in Claude Code:
Launch Claude Code and check registered tools:
```powershell
claude
> /mcp
```
All 195 tools (`tia_*`, `hmi_*`, `plcsim_*`, `docs_*`, `plc_online_*`) will appear in the active MCP tools list. You can immediately ask:
> *"Inspect the device tree of the active PLC and compile the software."*

---

### 3. Claude Desktop Setup

#### Configure `%APPDATA%\Claude\claude_desktop_config.json`:
```json
{
  "mcpServers": {
    "tia-portal-v21": {
      "command": "C:\\path\\to\\TIA-MCP-Server\\release\\TiaOpennessMcp.exe",
      "args": ["--stdio"]
    }
  }
}
```
Restart Claude Desktop. The hammer icon (🛠️) in the input bar will display all 195 tools.

---

### 4. Cursor & VS Code (Cline / Continue / Roo-Code)

#### In Cursor Settings:
1. Open **Cursor Settings** $\rightarrow$ **Features** $\rightarrow$ **MCP Servers**.
2. Click **+ Add New MCP Server**.
3. Set **Type**: `command`
4. Set **Command**: `C:\path\to\TIA-MCP-Server\release\TiaOpennessMcp.exe --stdio`

#### In Cline / Roo-Code (`cline_mcp_settings.json`):
```json
{
  "mcpServers": {
    "tia-portal-v21": {
      "command": "C:\\path\\to\\TIA-MCP-Server\\release\\TiaOpennessMcp.exe",
      "args": ["--stdio"],
      "disabled": false,
      "autoApprove": []
    }
  }
}
```

---

### 5. HTTP & SSE Daemon Mode (Web Dashboards & Multi-Agent Orchestrators)

To run the server as a persistent HTTP/SSE service accessible across multiple agents or web interfaces:

```powershell
.\release\TiaOpennessMcp.exe --http --port 5001
```

- **MCP Endpoint**: `POST http://localhost:5001/mcp`
- **Server-Sent Events (SSE)**: `GET http://localhost:5001/sse`
- **Health & Telemetry**: `GET http://localhost:5001/status`
- **Console diagnostics**: HTTP method/path, response status and duration, JSON-RPC methods, and tool execution progress are logged to stderr. Timeouts and request/tool errors are logged as they occur. Query strings and request bodies are omitted by default; to log them, set `"logHttpRequestDetails": true` in the `server` section of `config.json`. This can expose session IDs, credentials, PLC values, and project data in console logs.

#### Bearer Token Authentication

The HTTP/SSE listener requires a bearer token by default (`"requireBearerToken": true` in the `server` section of `config.json`). The server reads the token **only** from the environment variable `TIA_MCP_BEARER_TOKEN`; it is never stored in `config.json`. Every HTTP request, including `/status` and `/health`, must send the header `Authorization: Bearer <token>`. Requests without it, or with a different token, get `401 Unauthorized`. Only CORS preflight (`OPTIONS`) requests are exempt.

If the variable is missing or empty, the HTTP listener does not start and stderr shows `[Program] Failed to start HTTP server: Set the TIA_MCP_BEARER_TOKEN environment variable before starting the HTTP server.` In `HttpAndStdio` mode, stdio keeps working; in `--http` mode, the process exits with code 2 (`[Program] The HTTP listener is not running; exiting with code 2.`). The same happens when the listener cannot bind its port.

**1. Generate a token.** Any long random string works. To create a 256-bit random token in PowerShell:

```powershell
$bytes = New-Object byte[] 32
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$token = [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+','-').Replace('/','_')
$token   # copy this value; you need it for the clients
```

**2. Make the token available to the server.** Pick one of these options:

```powershell
# a) Current PowerShell session only, then start the server from the same window:
$env:TIA_MCP_BEARER_TOKEN = $token
.\release\TiaOpennessMcp.exe --http --port 5001

# b) Permanently for your Windows user (open a NEW terminal or restart the app afterwards):
[Environment]::SetEnvironmentVariable("TIA_MCP_BEARER_TOKEN", $token, "User")
```

The client setups in sections 1 to 4 start the server with `--stdio`. In that mode the HTTP listener does not run and **no token is needed**.

If an MCP client starts the server without `--stdio` (mode from `config.json`, default `HttpAndStdio`), the HTTP listener runs as well and the server inherits the client's environment. Either set the user variable (option b) and restart the client, or put the token into the `env` block of the client's server entry, for example in `claude_desktop_config.json` or `mcp_config.json`:

```json
"tia-portal-v21": {
  "command": "C:\\path\\to\\TIA-MCP-Server\\release\\TiaOpennessMcp.exe",
  "args": [],
  "env": { "TIA_MCP_BEARER_TOKEN": "<your-token>" }
}
```

**3. Configure the HTTP client.** Send the same token with every request:

```powershell
# Quick check: returns the status JSON with the token, 401 without it
Invoke-RestMethod http://localhost:5001/status -Headers @{ Authorization = "Bearer $env:TIA_MCP_BEARER_TOKEN" }
curl.exe -i -H "Authorization: Bearer $env:TIA_MCP_BEARER_TOKEN" http://localhost:5001/status
```

For Claude Code, register the HTTP endpoint with the header:

```powershell
claude mcp add --transport http tia-portal-v21 http://localhost:5001/mcp --header "Authorization: Bearer <your-token>"
```

Clients that use a JSON configuration (Cursor, Cline, custom orchestrators) usually accept a `headers` object next to the URL:

```json
"tia-portal-v21": {
  "url": "http://localhost:5001/mcp",
  "headers": { "Authorization": "Bearer <your-token>" }
}
```

**Security notes:**
- Treat the token like a password. Do not commit it, paste it into tickets, or put it into `config.json`. Anyone with the token can call every tool, including PLC download and PLCSIM control.
- To rotate the token, set a new value, restart the server, and update all clients.
- Setting `"requireBearerToken": false` disables authentication completely. Only do this on an isolated machine where nothing else can reach the port.
- Browser-based clients additionally need their origin in `TIA_MCP_CORS_ALLOWED_ORIGINS` (comma-separated, for example `http://localhost:3000`). Without it, no CORS headers are sent.

#### Status Endpoint (`GET /status`)

`GET /status` (also `/health` and `/`) needs the bearer token like every other request when `requireBearerToken` is `true` (the default). Besides the cached PLCSIM connection it reads only the name and path of the attached TIA Portal project. That Openness read can block while TIA Portal is busy, so at most one runs at a time and `/status` waits for it at most 1 s; after that it answers with the last known name and path and `projectBusy: true`. Example answer:

```json
{
  "server": "TiaOpennessMcp",
  "version": "3.1.0",
  "mode": "Http",
  "port": 5001,
  "processId": 12345,
  "connected": true,
  "attachedPid": 6789,
  "projectName": "MixingLine",
  "projectPath": "D:\\Projects\\MixingLine\\MixingLine.ap21",
  "projectError": null,
  "projectBusy": false,
  "plcsim": { "connected": true, "instanceName": "PLC_1", "error": null },
  "toolCount": 195,
  "activeSseSessions": 0,
  "uptimeSeconds": 8040,
  "stats": {
    "startedAt": "2026-12-19T07:12:03.1234567Z",
    "uptimeSeconds": 8040,
    "httpRequests": 1874,
    "httpUnauthorized": 2,
    "toolCalls": 412,
    "toolErrors": 3,
    "toolCallsInProgress": 0,
    "topTools": [ { "name": "tia_get_block_code", "calls": 120 }, { "name": "tia_compile", "calls": 41 } ],
    "lastToolCall": { "name": "tia_compile", "at": "2026-12-19T09:25:51.0000000Z", "secondsAgo": 12, "durationMs": 850, "isError": false },
    "lastError": { "tool": "tia_import_sd_block", "message": "Error executing ...", "at": "2026-12-19T09:01:10.0000000Z", "secondsAgo": 1493 }
  }
}
```

| Field | Meaning |
| :--- | :--- |
| `processId` | PID of the server process. |
| `connected`, `attachedPid`, `projectName`, `projectPath` | TIA Portal attachment (see `tia_connect`). |
| `projectError` | `null`, or the error from reading the project name and path (for example after TIA Portal closed the project). `connected` can still be `true` then; treat the attachment as unusable. |
| `projectBusy` | `true` when reading the project name and path took longer than 1 s (TIA Portal busy); name and path are then the last values read for the currently attached project (empty if none was read yet). A read that finishes later still updates these values. |
| `plcsim` | Cached PLCSIM Advanced connection (`plcsim_connect`); `error` is set only when the PLCSIM API cannot be loaded. |
| `stats.httpRequests`, `stats.httpUnauthorized` | HTTP requests since start, and how many got `401`. |
| `stats.startedAt`, `stats.uptimeSeconds` | Start time of the server process (UTC) and seconds since then. |
| `stats.toolCalls`, `stats.toolErrors`, `stats.toolCallsInProgress` | Tool calls from all transports (stdio and HTTP/SSE) since start; errors are calls that returned `isError: true` or threw. |
| `stats.topTools` | The five most-called tools. Calls of unknown tool names are counted together as `(unknown tool)`. |
| `stats.lastToolCall`, `stats.lastError` | The last call and the last failed call (`null` until there is one). `lastError.message` is the first text of the error result, at most 300 characters. |

#### Tray App: Autostart and Status Icon (`TiaMcpTray`)

`tray/TiaMcpTray` is a small Windows notification-area app (WinForms, .NET Framework 4.8). It starts the server in HTTP mode when you log on, polls `/status` every 5 seconds and shows the state as an icon. It runs in your user session on purpose: TIA Portal Openness needs an interactive user session, so a Windows service does not work.

**Build and first start:**

```powershell
cd C:\path\to\TIA-MCP-Server\src
dotnet build -c Release
cd ..\tray\TiaMcpTray
dotnet build -c Release
.\bin\Release\net48\TiaMcpTray.exe
```

The tray needs the DLLs in its output folder (it reads the server's `config.json` with the same `System.Text.Json` parser as the server), so copy the whole folder if you move it. It finds `TiaOpennessMcp.exe` next to itself or, in the repository layout, in `src\bin\Release\net48`. Set `TIA_MCP_BEARER_TOKEN` as a user variable first (see above); the tray reads it from the user environment and passes it to the server. The first start adds the **Start with Windows** entry (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, value `TiaMcpTray`); untick it in the menu to remove it. `TiaMcpTray.exe --autostart on|off` sets it from a script, `--no-start` opens the tray without starting the server.

**Icon colours:**

| Icon | Meaning |
| :--- | :--- |
| Green | Server answers and is attached to a TIA Portal project. |
| Yellow | Server answers but no TIA Portal instance is attached, TIA Portal is busy (`projectBusy`) or the attached project cannot be read (`projectError`), the server is starting, busy (port open but no answer within 4 s), or waiting for an automatic restart. |
| Red | Server crashed or cannot start, the HTTP listener failed, the token is missing or rejected (`401`), another program answers on the port, or `TiaOpennessMcp.exe` was not found. |
| Grey | Server stopped on purpose. |

**Statistics:** hovering shows the state, the project, uptime, tool calls and errors, and the last tool call. The right-click menu shows the project, the PLCSIM instance, uptime and PID, tool calls, errors and HTTP requests, the last call and the last error, and the five most-used tools. A click on the icon (or **Show details…**) opens a window with all values, including the last error message.

**Menu actions:** Start, Stop and Restart server; Open log / Open log folder; Copy MCP URL; Start with Windows; Restart server after a crash; Show notifications; Edit settings; Exit (stops the server the tray manages).

**Behaviour:**
- **Stop** sets the named event `Local\TiaOpennessMcp_Shutdown_<pid>`. The server in `--http` mode waits for it next to Ctrl+C, stops the HTTP listener and closes an open S7CommPlus connection. If a server the tray started itself has not exited after 15 s (or is an older build without the event), the tray kills it. Adopted and other servers are never killed.
- **Crash restart:** if the server exits without a Stop, the tray restarts it after 5, 10, 30, 60 and 120 s. After 5 restarts within 10 minutes it stops trying and shows a red icon.
- **Already running:** before every start (also an automatic restart) the tray checks the port; if anything accepts the connection there, it does not start a second server. A standalone server (`mode: "Http"`) whose executable path is exactly the tray's `TiaOpennessMcp.exe` is adopted: its crashes are noticed and Stop asks it to shut down, but its output is not logged and it is never killed. Every other server, for example one an MCP client started in `HttpAndStdio` mode, is only shown; Stop asks it to shut down through its event (which only `--http` servers have) and never kills it.
- **Token:** the tray reads `TIA_MCP_BEARER_TOKEN` from its own, the user and the machine environment, passes it to the server it starts, and sends it with the status poll only when `requireBearerToken` is `true`. A poll answer that is not from TiaOpennessMcp is shown as an error. The token is never logged.
- **Log:** the server's output (UTF-8: the tray sets `TIA_MCP_UTF8_OUTPUT=1`, which makes the server write its redirected stdout/stderr as UTF-8) and the tray's own messages go to `%LOCALAPPDATA%\TiaMcpTray\logs\server-YYYYMMDD.log`; files older than 14 days are deleted at startup and each new day.
- **Rebuilding:** stop the server from the tray before `dotnet build`, because the running server locks its output folder. After the build, start it again (the Openness dialog in TIA Portal appears again on the next `tia_connect` if the executable changed).

**Settings** (`%LOCALAPPDATA%\TiaMcpTray\settings.json`, created on first start; restart the tray after editing):

| Key | Default | Meaning |
| :--- | :--- | :--- |
| `ServerExePath` | `""` | Full path of `TiaOpennessMcp.exe`. Empty: next to the tray, then `src\bin\Release\net48` (or `Debug`) in the repository. |
| `ServerArguments` | `"--http"` | Server arguments. Keep it in HTTP-only mode (for example `--http --port 5002`); `HttpAndStdio` exits at once without a stdio client. The tray follows `--port`/`-p` and `--config`/`-c` for the URLs it polls and copies. |
| `StatusUrl` | `""` | Empty: `server.host` from the server's `config.json` (comments allowed, as for the server; without `host` the server's default `http://localhost:5001/`), or `http://localhost:<port>/` with `--port`, plus `status`. Set: polled as is; the MCP URL and port are taken from it. |
| `PollIntervalSeconds` | `5` | Poll interval, 1 to 300 seconds. |
| `StartServerOnLaunch` | `true` | Start the server when the tray starts. |
| `AutoRestart` | `true` | Restart the server after a crash (also in the menu). |
| `ShowNotifications` | `true` | Balloon notifications on crashes and state changes (also in the menu). |

---

### 6. First-Time Connection Checklist & Troubleshooting

| Step | Action | Expected Output / Result |
|:---:|:---|:---|
| **1** | Open Siemens TIA Portal V21 | Project is open and visible on screen |
| **2** | Run `register-whitelist.ps1` as Admin | `[OK] Whitelist entry registered in registry` |
| **3** | Prompt agent: *"Check TIA status"* | First-time Siemens dialog: click **"Always allow"** |
| **4** | Agent calls `tia_get_status` | Returns PID, project name, path, and `connected: true` |
| **5** | Start S7-PLCSIM Advanced V8.0 | Virtual PLC in `Run` state with IP assigned |
| **6** | Agent calls `plcsim_connect` | Returns `Connected to PLC_1, cached N tags` |

> [!TIP]
> **Sub-Second Latency**: The MCP server holds live COM and shared-memory handles in memory. Once connected, operations like reading/writing tags execute in **< 5 milliseconds**, and block exports take **< 100 milliseconds**.

## Command-Line Usage

```text
TiaOpennessMcp.exe [options]

Options:
  --help, -h                             Show help message
  --stdio                                Run as stdio MCP server (for AI agents)
  --http                                 Run as standalone HTTP/SSE daemon
  --port <port>, -p <port>               Specify custom HTTP port (default: 5001)
  --pid <pid>                            Attach to specific TIA Portal process ID
  --config <path>, -c <path>             Load specific config.json file
  --test                                 Execute rapid TIA Portal connectivity test
  --export-schemas [dir]                 Export all 195 MCP tool JSON schemas
  --render-hmi INPUT --output OUTPUT     Offline PNG/overlay/layout JSON rendering
    [--screen GROUP/NAME] [--language en-US] [--scale 2]
  --register-whitelist                   Register SHA-256 hash in Siemens AllowList
  --run-sequence-test [report.md]        Execute automated online sequence verification
```

---

## Packaged Agent Skills

This repository includes 3 turnkey agent skills located in `.agents/skills/`:

1. **`tia-portal-openness`** ([SKILL.md](.agents/skills/tia-portal-openness/SKILL.md)):
   Comprehensive programmatic engineering of TIA Portal hardware, SCL logic, tag tables, WinCC Unified screens, and compiler diagnostics.
2. **`figma-to-wincc-unified`** ([SKILL.md](.agents/skills/figma-to-wincc-unified/SKILL.md)):
   Automated design-to-code pipeline converting visual Figma layouts and SVG vectors into functional WinCC Unified screens.
3. **`plcsim-sequence-tester`** ([SKILL.md](.agents/skills/plcsim-sequence-tester/SKILL.md)):
   Automated Hardware-in-the-Loop sequence testing on S7-PLCSIM Advanced controllers with parameterized testing, 80ms telemetry capture, and markdown report generation.

---

## Version History & Bug Fixes

### [Unreleased]
* New: `TiaMcpTray` (`tray/TiaMcpTray`), a Windows tray app that starts the server in HTTP mode at logon, shows its state as a green/yellow/red/grey icon with statistics in the tooltip and the right-click menu, restarts it after a crash, and offers Start/Stop/Restart, log, URL copy and autostart toggles. See *Tray App* in the HTTP/SSE daemon section.
* `/status` reports `processId`, the cached PLCSIM connection (`plcsim`) and usage statistics (`stats`: HTTP requests, 401s, tool calls, errors, calls in progress, the five most-used tools, last call, last error). Existing fields are unchanged.
* `--http` mode also shuts down cleanly when the named event `Local\TiaOpennessMcp_Shutdown_<pid>` is set, so a supervisor without a console can stop it.
* `--http` mode exits with code 2 when the HTTP listener does not run (missing token, port in use) instead of idling without serving anything.
* `TIA_MCP_UTF8_OUTPUT=1` makes the server write redirected stdout/stderr as UTF-8 (used by the tray app).
* `/status` no longer fails when reading the project name throws (for example after TIA Portal closed the project); the error is reported in the new `projectError` field. Reading the project waits at most 1 s (one read at a time), then `/status` answers with the last known values and `projectBusy: true`.

### [v3.1.0] - 2026-12-19
* Highlight: SIMATIC SD support (TIA Portal V21). Read blocks and UDTs as SIMATIC SD (`tia_get_block_code` with `format: "sd"`), export them for Git (`tia_export_project_files` with `block_format`), import or replace one block or UDT (`tia_import_sd_block`), and export, create and delete project-library types as SIMATIC SD (`tia_export_library_type_sd`, `tia_create_library_type_from_sd`, `tia_delete_library_type`). `plc_go_offline` ends TIA Portal's online connection, which SIMATIC SD calls need.
* 5 new tools, 195 in total (190 in v3.0.1).
* Compatibility: TIA Portal V21 and V21.1 (same build, see the V21 / V21.1 entry below). S7-PLCSIM Advanced V8.0 is unchanged.
* Docs: the HTTP/SSE daemon section explains how to create and configure the bearer token (`TIA_MCP_BEARER_TOKEN`, client headers, `401` behaviour, rotation); the `config.json` reference lists `requireBearerToken` and `logHttpRequestDetails` and corrects the `enableCors` description.
* Updated the reported MCP server version and assembly metadata to v3.1.0.
* New tool `plc_go_offline` (195 tools): ends TIA Portal's own online connection to a PLC with `OnlineProvider.GoOffline`, like "Go offline" in TIA Portal. Nothing is written to the CPU and the project is not changed, but a CPU in HOLD (testing with breakpoints) always goes to STOP when TIA Portal goes offline, and Openness cannot read the CPU operating state. So the call only reports the state unless `confirm: true` is passed. It does nothing when the PLC is already offline, and waits up to 10 s while TIA Portal is still connecting or disconnecting. TIA Portal refuses SIMATIC SD exports and imports while the PLC is online, and until now the connection could only be ended in the TIA Portal UI (`plc_online_disconnect` only closes the server's own S7CommPlus connection).
* SIMATIC SD (read only): `tia_get_block_code` has `format: "sd"`. It returns the `.s7dcl` document in `Source` (`SourceFileExtension` `.s7dcl`) and the `.s7res` YAML with multilingual comments in the new `SdResources` field. It uses `PlcBlock.ExportAsDocuments` and `PlcType.ExportAsDocuments` (TIA Portal V21) and works for LAD, FBD, SCL, mixed-language blocks, DBs and UDTs. STL and GRAPH are rejected with a hint to use `source` or `xml`, and so are know-how protected objects. `auto` is unchanged.
* `tia_export_project_files` has a new `block_format` parameter: `simaticml` (default, unchanged), `sd` or `both`. With `sd`, blocks and UDTs are written as `<name>.s7dcl` (and `<name>.s7res` when there are multilingual comments). STL and GRAPH blocks keep their `.xml` and are listed in the new `Warnings` field.
* `tia_export_project_files` with SIMATIC SD writes the `.s7dcl` and `.s7res` of one object as a pair: if replacing the second file fails, the first is restored from a backup, so a declaration never stands next to old comments, and the export counters only count completed pairs.
* Library SD review fixes: `tia_create_library_type_from_sd` fails (and rolls back) when TIA Portal reports a syntax error or a test instance that could not be generated, even with state `Warning`, and when the new version has no test instance; it never releases a second version under an existing number. A version number that two versions share is refused by export and delete instead of picking one. `tia_export_library_type_sd` with `output_directory` now replaces existing files. The PLC and group selection, the document source and the delete matrix run in one flow with offline tests.
* Library SD review round 3: `tia_create_library_type_from_sd` and a real `tia_delete_library_type` write only inside a project transaction of the attached project (the delete `dry_run` needs none). File documents are copied into a private snapshot that the checks and TIA Portal both read. `mode: "version"` does not replace a fail-safe PLC object or one whose safety status is unknown. The test instance is matched by version GUID, and every TIA Portal message is scanned for failures. `tia_export_library_type_sd` publishes the document set with `output_directory` as one unit, byte-identical, and removes stale `.s7res`/`.libinfo`/`.libint` files of the type (only for SIMATIC SD; a failed export or one without `.s7dcl` changes nothing). The duplicate version check is one shared resolver.
* `tia_import_sd_block` review fixes: the open project transaction is bound to the project it was opened on, and project switches (`tia_connect`, `tia_open_project`, …) wait for a running transaction call. A failed nested call can no longer be committed by the outer call, also when its commit check throws; a project switch from inside a transaction is refused and rolls it back. An existing PLC data type is classified from its own SIMATIC SD declaration: a fail-safe type, or one whose status cannot be established, is not replaced. A replaced object must be reported by TIA Portal as imported. `dry_run` is decided before the dispatcher asks for a transaction, so previews need no exclusive access; invalid values fail before any transaction. `S7_Safety` only counts as an attribute name inside `{ ... }`, so a block named `"S7_Safety"` or an author `S7_Safety` is no longer refused. After the import the object, its `IsConsistent` state and (for blocks) its number must be readable, otherwise the import is rolled back; a collision check that cannot run is reported as such.
* `tia_export_project_files` with SIMATIC SD: when an object loses its last comment, its previous `.s7res` is deleted together with the new `.s7dcl` (only with `remove_stale` and when the previous manifest lists it). A failed delete restores both files, is reported in `Errors` and keeps the manifest entries; a stale file that cannot be deleted no longer aborts the export. Backups of read-only files no longer stay behind after a restore. The STL/GRAPH fallback warning is only added once the `.xml` was written. Failed exports keep their previous files even when Openness fails before writing anything, a case-only rename no longer deletes the new files, and a malformed, unreadable or read-only `tia-export.json` is reported instead of aborting the export (the manifest is replaced through a temporary file). Only canonical manifest paths are managed (an 8.3 short-name segment such as `PRODUC~1` is neither managed nor written), nothing is written or deleted through a junction or symbolic link, the manifest is decoded strictly, a trailing separator in `output_directory` no longer hides previous entries, and exports are serialized.
* `tia_get_block_code` rejects `format: "sd"` together with `with_dependencies: true` instead of silently returning only the requested block: SIMATIC SD exports one object per call.
* SIMATIC SD is not lossless (OB type and number, IEC check, alarms, supervisions and some block attributes are not part of it), so SimaticML stays the default for restorable exports.
* New tool `tia_import_sd_block` (191 tools): import or replace one block (OB, FB, FC, DB) or UDT from a SIMATIC SD `.s7dcl` document and its optional `.s7res` (inline or as a `.s7dcl` file, with the `.s7res` next to it). It uses `PlcBlockComposition.ImportFromDocuments` / `PlcTypeComposition.ImportFromDocuments` with `Override` for an existing object, which stays in its folder, and runs in a project transaction, so a failed import changes nothing. Fail-safe objects (`S7_Safety` pragma or an existing F-block), know-how protected objects and a kind mismatch are refused. OBs are refused unless `allow_ob: true`, because TIA Portal imports them as program cycle OBs with an automatic number. `dry_run` checks without changes, `inactive_cultures` maps to `SkipInactiveCultures` / `ActivateInactiveCultures`. The tool does not compile; `IsConsistent` in the result says when `tia_compile` is needed.
* `tia_import_sd_block` hardening: a context-aware scanner replaces the regex comment stripping, so line comments such as `// (*` and `// *)` can no longer hide an `S7_Safety` pragma; unclosed comments or literals and `S7_Safety` values other than `TRUE`/`FALSE` are refused as unclassifiable. `dry_run` must be a JSON boolean (`"true"`, `1`, `null` and the like are rejected instead of meaning `false`). A writing import needs an active project transaction and is refused with `"useTransactions": false`; a rollback that TIA Portal cannot confirm is reported as such.
* New library tools (194 tools), project library only:
  * `tia_export_library_type_sd` exports one type version with `LibraryTypeVersion.ExportAsDocuments` (format `SimaticSD` from `GetSupportedExportFormats`), inline or to `output_directory`. `include_version_info` adds the `.libinfo` (type GUID, version, author) and `.libint` (document hashes, dependencies) files. TIA Portal V21 refuses this for type versions of a global library ("Cannot export a version of a type in the global library").
  * `tia_create_library_type_from_sd` creates a type (`LibraryTypeComposition.CreateFromDocuments`) or a new version of a type (`LibraryTypeVersionComposition.CreateFromDocuments`) from `.s7dcl`/`.s7res`. TIA Portal needs the PLC block group or PLC data type group as target environment and creates the FB, FC or UDT there as the test instance of the new in-work version, so a PLC object of the same name is refused for a new type. A new version of a type whose latest version is in work needs `override: true`. `release: true` releases the version (`LibraryTypeVersion.Release`). OBs, DBs and `S7_Safety` documents are refused. Runs in a project transaction.
  * `tia_delete_library_type` deletes a type or one version, refused while a version has instances in a PLC, dependents or master copies. A single in-work version is discarded instead (`LibraryTypeVersion.Discard`), which puts its test instance back to the previous version; discarding the only version removes the type and its test instance and needs `delete_test_instance: true`.
* Library SD review fixes: `tia_create_library_type_from_sd` needs `plc_name` when the project has several PLCs (never the first PLC by device order), checks `release_version` before anything is created and keeps dots in `file_name` (`Pump.v2` reads `Pump.v2.s7dcl`). `tia_delete_library_type` rejects a `dry_run` that is not a JSON boolean, and a dependency count it cannot read blocks the delete instead of counting as 0.
* `tia_delete_block` and `tia_delete_plc_type` refuse the test instance of an in-work library type version. TIA Portal does not delete it and shows a modal dialog ("Löschen oder Ersetzen nicht möglich", 0026:000074) that blocks the Openness call until someone closes it.
* TIA Portal V21 / V21.1: the SIMATIC SD calls (`ExportAsDocuments` and `ImportFromDocuments`, available since V20, and the library `ExportAsDocuments` / `CreateFromDocuments`) are in the V21 Openness API that V21.1 also uses, so the same build runs on both. Tested live on V21.0 only. V21.1 writes richer `.s7dcl` files (an `S7_MLC`/`S7_Comment` pragma pair per comment, reference-language comments in the `.s7dcl`), so the first SD export after upgrading to V21.1 changes every file once.

### [v3.0.1] - 2026-12-17
* `tia_get_tags` and `tia_get_plc_tag_info` read multilingual tag comments in the project editing language, with the same fallback as `tia_create_plc_tag` and `tia_update_plc_tag`. This fixes the empty comment listed as a known issue in v3.0.0.
* `tia_compile` has a new optional `type_name` parameter that compiles one PLC data type instead of the whole PLC software. TIA Portal does not allow compiling inside the import transaction, so `tia_import_plc_type` now points to `tia_compile` with `type_name` when an imported type is inconsistent. A blank or unknown `type_name` is an error and never falls back to compiling the PLC.
* `tia_list_plc_types` reports the actual `IsConsistent` value of each type.
* The schema tests validate array item types against the checked-in schemas, including watch table rows and software unit relations.
* Updated the reported MCP server version and assembly metadata to v3.0.1.

### [v3.0.0] - 2026-12-17
* 37 new tools, 190 in total (153 in v2.14.1).
* PLC download, upload and compare: `plc_list_download_targets`, `plc_download`, `plc_compare_online`, `plc_compare`, `plc_upload`. Downloads need `confirm: true`; stopping the CPU, reinitializing data, protection changes and trusting a TLS certificate each need their own flag.
* PLCSIM Advanced instances and snapshots: `plcsim_create_instance`, `plcsim_set_power`, `plcsim_delete_instance`, `plcsim_archive_storage`, `plcsim_retrieve_storage`.
* Transactions: project-changing tools run in one TIA Portal transaction each (`tia.useTransactions` in `config.json`, default on).
* Library operations: `tia_list_library_content`, `tia_instantiate_library_type`, `tia_instantiate_master_copy`, `tia_library_update_check`, `tia_update_project_from_library`.
* PLC tags: `tia_create_plc_tag`, `tia_update_plc_tag`, `tia_delete_plc_tag`.
* Watch and force tables (offline only, nothing is modified or forced on a CPU): `tia_list_watch_tables`, `tia_get_watch_table`, `tia_create_watch_table`, `tia_set_watch_table_rows`, `tia_delete_watch_table`.
* Safety, read-only: `tia_get_safety_info` (F-signatures, runtime groups, settings; new reference `Siemens.Engineering.Safety`).
* CPU diagnostics, read-only: `plc_online_get_diagnostics`. It uses the S7CommPlus driver over TCP/IP, not Openness, so it does not work with S7-PLCSIM Advanced in PLCSIM (Softbus) mode. Not verified against a CPU yet.
* Software units: `tia_list_software_units`, `tia_create_software_unit`, `tia_update_software_unit`, `tia_delete_software_unit`.
* Version Control Interface: `vci_list_workspaces`, `vci_create_workspace`, `vci_export_object`, `vci_synchronize`, `vci_delete_workspace`. `vci_export_object` creates a missing `relative_folder` first; watch tables are not supported by VCI.
* Style guide checks: `tia_styleguide_list_rule_sets`, `tia_styleguide_load_rule_sets`, `tia_styleguide_run`. They need the TIA Portal Test Suite option package and license. Not verified yet.
* Test status: all other new tools were tested against S7-PLCSIM Advanced V8 (CPU 1517F). Open: hardware compare (needs two PLCs), upload into an empty project, master copies (none available).
* Known issues: `tia_delete_watch_table` returns an empty `Transaction` field; `tia_get_plc_tag_info` returns an empty comment for a tag that has one.
* Updated the reported MCP server version and assembly metadata to v3.0.0.

### [v2.14.1] - 2026-11-30
* #14: OB `CyclicTime` and `PhaseOffset` now use the unit of the target CPU. Openness stores them in milliseconds on the classic S7-1200 and in microseconds on S7-1500 and S7-1200 G2; 2.14.0 assumed microseconds everywhere, so on S7-1200 `tia_set_block_attribute` wrote 100000 for 100 ms and TIA rejected it. The CPU family is read from the CPU's order number (the generation digit tells classic S7-1200 from G2). `tia_set_block_attribute` converts `ms`/`us` to that unit and refuses time values when the family cannot be determined; `tia_import_block` warnings and read-back and `tia_get_block_attributes` (`Unit`, `ValueMs`) use the same unit.
* Updated the reported MCP server version and assembly metadata to v2.14.1.

### [v2.14.0] - 2026-11-27
* #3: Non-ASCII text (ä, ö, å, °) is no longer corrupted. Stdio requests are read as UTF-8, HTTP requests as UTF-8 unless `Content-Type` names another known charset, `tia_import_scl_block` writes its temporary source as UTF-8 with BOM, and the HMI text tools decode numeric references such as `&#196;`.
* #4: Added `hmi_delete_tag`: delete one HMI tag after a best-effort reference scan; a referenced tag, or one whose scan was incomplete, is kept by default.
* #5: `hmi_import_json` accepts flags enums such as `WindowFlags` as names separated by `,` or `|`, or `None`.
* #6: Re-importing unchanged Singlebit/Bitmask dynamizations updates the mapping tables in place; a changed condition type or bit needs `onConflict: "replace"`, reordered entries are refused, and the dry run reports both. `hmi_set_tag_dynamization` runs in one transaction.
* #7: In `hmi_import_json`, a missing or `null` `text`, `dynamizations` or `events` key keeps that part of the item unchanged; before, such items lost their dynamizations and events.
* #8: `hmi_import_json` checks the screen item order against the file (`zOrder`: `keep` reports `zOrderWarnings`, `require` fails and rolls back).
* #9: Script read-back ignores line endings and trailing whitespace (`hmi_import_json`, `hmi_set_event_script`, `hmi_create_navigation_button`).
* #10: Added `hmi_rename_tag`: rename one HMI tag in place, read back the references found before, and optionally replace exact string literals in scripts.
* #11: Added `tia_delete_plc_type`, `tia_rename_plc_type` and `tia_rename_block`.
* #12: `tia_import_scl_block` has a `backup` parameter; an inconsistent existing block is compiled once before the backup; if it stays inconsistent, the import stops without replacing the block, and the error says whether that compile ran.
* #13: `tia_import_block`, `tia_import_scl_block` and `tia_import_plc_type` accept a server-local `file_path` instead of inline text; a file without a BOM must be UTF-8, and a file with a BOM is read by its BOM.
* #14: Added `tia_set_block_attribute` for OB `CyclicTime`, `PhaseOffset` and `PriorityNumber`; `tia_import_block` warns about OB cycle times that look like milliseconds, and `tia_get_block_attributes` returns the OB cycle attributes.
* #15: `hmi_update_screen_item` also sets `Enabled`, `OutputFormat`, text alignment, a screen window's `Screen`, `Text` and `Font`.
* #16: `tia_get_block_code` returns the source text TIA Portal generates for SCL, STL and DB blocks and for UDTs (`format`, `include_xml`, `with_dependencies`); `ExtractedScl` is deprecated.
* #17: `hmi_compile` selects the HMI like the other HMI tools (`target_name`; `target_device` is an alias) and reports the compiled object.
* #18: Added `tia_get_compile_state`; `tia_compile` reports `UpToDate` and a `Note` when nothing needed compiling.
* #19: Added `hmi_get_runtime_settings` and `hmi_set_start_screen`.
* #20: Added technology object tools: `tia_list_technology_objects`, `tia_get_technology_object_parameters`, `tia_create_technology_object` and `tia_set_technology_object_parameters`.
* #21: `plcsim_list_instances` returns an object with runtime and API diagnosis instead of an array (breaking change); all `plcsim_*` tools explain a missing S7-PLCSIM Advanced API, and API folders newer than 8.0 are accepted.
* #22: `hmi_patch_json` has an `expectTag` guard, keeps omitted `readOnly`/`useIndirectAddressing` values, checks `require` items before changes and reports unknown fields; the patch format is documented in full.
* These fixes were tested offline only (fakes, reflection on the V21 types, pure helpers and schema checks). None of them was run against a live TIA Portal, WinCC Unified or S7-PLCSIM Advanced.
* Updated the reported MCP server version and assembly metadata to v2.14.0.

### [v2.13.0] - 2026-11-26
* Fixed `hmi_import_json` failing on every `HmiIOField` ("Exception has been thrown by the target of an invocation"): the compact type defaults include `ShowInputHint`, which Openness V21 can read but not set. Properties that already have the requested value are no longer written.
* `hmi_import_json` errors now name the screen item or HMI tag, the property and the inner Openness exception instead of a bare `TargetInvocationException`.
* `hmi_import_json` accepts internal HMI tags without `connection`/`plcTag`, and skips a tag that has a connection but no PLC tag with a warning instead of failing the import.
* Added the `output_format` parameter to `hmi_add_io_field`.
* Updated the reported MCP server version and assembly metadata to v2.13.0.

### [v2.12.0] - 2026-11-26
* Added hardware configuration tools: catalog lookup, device creation from order numbers or installed GSDML, plug locations, module/submodule plugging, rename and delete (`tia_find_module_types`, `tia_create_device`, `tia_list_plug_locations`, `tia_plug_module`, `tia_rename_hardware`, `tia_delete_hardware`), and IO address reading (`tia_get_io_addresses`).
* Added PROFINET network tools: subnets, IO systems, IO device assignment, IP addresses and PROFINET device names (`tia_list_network`, `tia_create_subnet`, `tia_connect_to_subnet`, `tia_create_io_system`, `tia_connect_to_io_system`, `tia_set_network_node`).
* Added CAx/AutomationML export and import (`tia_export_aml`, `tia_import_aml`), a deterministic project export for version control (`tia_export_project_files`), project archive and retrieve (`tia_archive_project`, `tia_retrieve_project`) and a JSONL cross-reference export (`tia_export_cross_references`).
* Updated the reported MCP server version and assembly metadata to v2.12.0.

### [v2.11.0] - 2026-11-17
* Added read-only online PLC value tools (`plc_online_connect`, `plc_online_get_status`, `plc_online_disconnect`, `plc_online_list_datablocks`, `plc_online_browse`, `plc_online_read_tags`): read current values from a real S7-1200/S7-1500 over S7CommPlus by symbolic name, without TIA Portal. TLS for TIA V17+ projects, HarpoS7 legacy login for older ones (DotNetProjects.S7CommPlusDriver, LGPL-3.0). No write or operating-state tools.
* Stdout now carries only JSON-RPC messages; other console output goes to stderr. An open PLC connection is closed when the server stops.
* Updated the reported MCP server version and assembly metadata to v2.11.0.

### [v2.10.1] - 2026-11-17
* The server no longer attaches to TIA Portal on its own: not at startup and not when a project tool runs unattached. Attaching to a busy TIA Portal (for example one running a firmware update) blocked the MCP handshake until the client timed out. Call `tia_list_processes`, then `tia_connect` with a `process_id` (now required; no fallback to another instance).
* `tia.autoConnect`, `tia.preferredProcessId` and `--pid` are ignored. `--test [pid]` attaches only to the given PID.
* Updated the reported MCP server version and assembly metadata to v2.10.1.

### [v2.10.0] - 2026-11-16
* Added Siemens online documentation tools (`docs_search`, `docs_read_page`, `docs_get_toc`, `docs_list_publications`) for the TIA Portal, STEP 7, WinCC Unified, Openness and PLCSIM documentation; they need internet access but no TIA connection.
* Fixed the Openness AllowList registration format.
* Updated the reported MCP server version and assembly metadata to v2.10.0.

### [v2.9.0] - 2026-11-13
* Added direct global-DB member attribute reads with exact PLC/DB/member targeting and explicit metadata limits; PLC text-list inventory remains deferred because no complete V21 API contract was verified.
* Updated the reported MCP server version and assembly metadata to v2.9.0. No live TIA tests were run.

### [v2.8.0] - 2026-11-13
* Added PLC-scoped project-library instance discovery and HMI navigation-button creation with exact selection, script validation, and case-by-case test plans.
* Deferred library-type instantiation and HMI template creation because the bundled V21 APIs do not establish safe, type-independent creation contracts.
* Updated the reported MCP server version and assembly metadata to v2.8.0. No live TIA or HMI runtime tests were run.

### [v2.7.0] - 2026-11-13
* Added exact PLC block-group creation and read-only tag-table attribute inspection, with API-reported metadata boundaries and case-by-case test plans.
* Updated the reported MCP server version and assembly metadata to v2.7.0.
* No live TIA Portal tests were run; verify the new tools against a disposable project before production use.

### [v2.6.0] - 2026-11-13
* Added twelve bounded PLC read/mutation, project-creation, and HMI-structure tools with exact targeting, conflict rejection, read-back, and case-by-case test plans.
* Added read-back checks for PLC mutations and updated the reported MCP server version and assembly metadata to v2.6.0.
* No live TIA Portal or HMI mutation tests were run; use the disposable-project plans before production use.

### [v2.5.0] - 2026-11-13
* Added scoped PLC metadata, library/project-text discovery, and HMI screen-group/graphic-list discovery tools with bounded results and explicit completeness limits.
* Added case-by-case test plans for the new Siemens-facing read operations; live disposable-project verification remains pending.
* Updated the reported MCP server version and assembly metadata to v2.5.0.

### [v2.4.0] - 2026-11-13
* Added `hmi_set_expression_dynamization_entries` for replacing ordered WinCC Unified condition/value rows in place with typed values, conflict checks, and read-back verification.
* Updated the reported MCP server version and assembly metadata to v2.4.0.

### [v2.3.0] - 2026-11-13
* Added `tia_import_scl_block` for importing complete SCL source strings, with backup and restore around same-name block replacement plus optional compilation and editor opening.
* Updated the reported MCP server version and assembly metadata to v2.3.0.

### [v2.2.0] - 2026-11-12
* Added direct, in-place HMI item property read/update tools with allowlisting and readback verification.
* Added generic screen/item event-script read/write tools and an expression dynamization formula update tool that preserves unrelated entries.
* Updated the reported MCP server version and assembly metadata to v2.2.0.

### [v2.0.1] - 2026-11-11
* Reuse TIA-generated Singlebit mapping entries when Openness reports they already exist during entry creation.
* Updated the reported MCP server version and assembly metadata to v2.0.1.

### [v0.0.4] - 2026-11-10
* Added lossless HMI JSON export/import for bitmask converter entries, including the TIA-generated relevant masks.
* Updated the reported MCP server version and assembly metadata to v0.0.4.
* Fixed HMI JSON validation and application of dotted UDT member tag references.
* Reused TIA-generated Singlebit mapping entries to avoid duplicate-entry errors.

### [v0.0.3] - 2026-11-10
* Added screen, item, and property context to HMI JSON export errors for unsupported dynamizations and mapping entries.
* Updated the reported MCP server version and assembly metadata to v0.0.3.

### [v0.0.2] - 2026-10-03
* **Fixed CI / GitHub Actions Missing Siemens Assemblies**: Resolved `The type or namespace name 'Siemens' could not be found` build failure on CI/CD runners and machines without Siemens TIA Portal pre-installed. Added reference assemblies to `src/lib/` with automatic fallback in `TiaOpennessMcp.csproj`, ensuring clean compilation on any standard Windows machine.
* **Full Dependency Bundling (`CopyLocal / Private=True`)**: All required dependencies (`Siemens.Engineering.*`, `Siemens.Simatic.Simulation.Runtime.Api.x64.dll`, `System.Text.Json`, `Microsoft.Bcl.AsyncInterfaces`, etc.) are now automatically copied to the build output alongside `TiaOpennessMcp.exe`.
* **Zero-Dependency Runtime Capability**: Updated the runtime `AssemblyResolve` handler to search the application directory and `lib/` subfolder first. Any Windows machine running `TiaOpennessMcp.exe` from the release package will load all dependencies immediately without missing DLL errors.
* **Modernized GitHub Actions CI**: Removed deprecated `microsoft/setup-msbuild` action; standardized directly on `actions/setup-dotnet@v4` with native SDK compilation.
* **Pre-Compiled Release Package v0.0.2**: Published [`release/release0.0.2.zip`](release/release0.0.2.zip) containing the updated executable, configuration, whitelist registration script, and all runtime dependencies.

### [v0.0.1] - 2026-10-02
* Initial open-source release with 67 specialized industrial automation tools.
* TIA Portal V21 Openness integration (PLC logic, SimaticML, UDTs, tag tables, native diagnostics).
* WinCC Unified HMI generation from Figma design tokens and SVG vectors.
* S7-PLCSIM Advanced V8.0 live simulation, clock scaling, and automated sequence testing (`plcsim_run_sequence`).
* Packaged agent skills for Google Antigravity, Claude Code, and Cursor.

---

## Contributing & Development

### Rebuilding after Modifying Code
When developing the MCP server, active instances may hold an exclusive lock on `TiaOpennessMcp.exe`. Always terminate active instances before building:
```powershell
taskkill /F /IM TiaOpennessMcp.exe /T
dotnet build -c Release
```

### License
Distributed under the MIT License. See [LICENSE](LICENSE) for details.
