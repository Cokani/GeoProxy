# GeoProxy

**A lightweight AutoCAD .NET extension for editing LWPOLYLINE objects in large-coordinate drawings.**

GeoProxy addresses a practical problem encountered in AutoCAD: certain geometric operations, particularly TRIM, EXTEND and OFFSET, may fail or behave abnormally when working with objects located far from the World Coordinate System (WCS) origin.

Instead of modifying the drawing coordinates or relying on AutoCAD's native geometric editing commands, GeoProxy performs geometric calculations in a temporary local coordinate environment and writes the resulting geometry back to the original drawing.

## 1. Background

In large site plans and engineering drawings, objects are often located at coordinates far from the WCS origin.

Under certain circumstances, AutoCAD's native editing commands may fail to recognize or process these objects correctly. Typical symptoms include:

- TRIM or EXTEND cannot detect the target polyline.
- OFFSET fails to generate the expected offset curve.
- The cursor displays an unavailable-operation indicator when hovering over an otherwise valid object.
- Moving the object closer to the WCS origin temporarily resolves the problem, but changing the UCS does not.

These behaviors can make routine editing inconvenient, particularly when working with large-coordinate survey drawings, site plans and infrastructure projects.

GeoProxy provides alternative editing commands specifically for lightweight polylines (`LWPOLYLINE`).

## 2. Environment

| Item | Requirement |
|---|---|
| CAD platform | Autodesk AutoCAD 2022 |
| Operating system | Windows |
| Development interface | AutoCAD .NET API |
| Programming language | C# |
| Target object | Lightweight Polyline (`LWPOLYLINE`) |
| Runtime | .NET Framework compatible with AutoCAD 2022 |
| Dependencies | AutoCAD managed assemblies: `AcMgd.dll`, `AcDbMgd.dll`, `AcCoreMgd.dll` |

The project is designed for AutoCAD 2022. Compatibility with other AutoCAD versions has not been verified.

## 3. Implementation

GeoProxy does not move the original drawing objects or create temporary entities in the DWG database for geometric calculations.

Its basic workflow is:

1. **Local coordinate transformation**

   The target polyline and relevant boundary geometry are transformed into a temporary local coordinate system near the origin.

2. **In-memory geometric calculation**

   Geometric operations are performed on temporary curve objects using the AutoCAD .NET geometry API.

3. **Interactive preview**

   The calculated results are displayed through transient graphics, allowing the user to inspect and select the intended operation before committing it.

4. **Coordinate restoration**

   After confirmation, the resulting geometry is transformed back into the original WCS position and written to the drawing.

This approach separates the geometric calculation environment from the actual drawing coordinates, reducing the influence of large coordinate values on editing operations.

**Important:** GeoProxy is an alternative geometric processing workflow, not a modification or repair of AutoCAD's native TRIM, EXTEND or OFFSET implementation.

## 4. Commands

The current version provides three commands:

| Command | Function | Description |
|---|---|---|
| `GPO` | Offset | Offset a polyline to one or both sides |
| `GTRIM` | Trim | Select and remove multiple portions of a polyline |
| `GEXTEND` | Extend | Extend either or both ends of an open polyline |

### 4.1 GPO — Multiple Offset

Provides interactive offset operations on either side of the target polyline.

**Workflow:**

1. Enter `GPO`.
2. Select the target polyline.
3. Specify the offset distance.
4. Move the cursor to preview the offset direction.
5. Click to add the current offset direction to the operation set.
6. Repeat on the other side if required.
7. Press `Enter` to commit the selected offset operations.

The selected offset directions remain visible independently of cursor movement. Both sides can be selected and committed in one operation.

### 4.2 GTRIM — Multiple Trim

Allows multiple portions of the same polyline to be selected before applying the trimming operation.

**Visual feedback:**

- **Magenta:** Current segment under the cursor, indicating a potential trim operation.
- **Red:** Selected segment, retained in the operation set regardless of cursor position.

**Workflow:**

1. Enter `GTRIM`.
2. Select the target polyline.
3. Select the required cutting boundaries.
4. Move the cursor over a segment to preview the portion to be removed.
5. Click to add that segment to the selection set.
6. Repeat to select additional segments.
7. Click a selected segment again to remove it from the selection set.
8. Press `Enter` to execute all selected trim operations.
9. Press `Esc` to cancel the operation.

The algorithm maps selected segments back to the original curve parameter space, sorts and merges the selected intervals, and then performs the splitting operation.

This avoids relying solely on spatial proximity when determining which resulting fragments should be deleted.

### 4.3 GEXTEND — Multiple Extend

Supports extending either or both ends of an open polyline.

**Workflow:**

1. Enter `GEXTEND`.
2. Select the target polyline.
3. Select the required extension boundaries.
4. Hover over an endpoint to preview the extension.
5. Click to add that endpoint to the operation set.
6. Repeat for the opposite endpoint if required.
7. Press `Enter` to commit the selected extension operations.

The two endpoints can be selected independently and processed in a single operation.

## 5. Installation and Build

### 5.1 Compile

The project source code is provided together with a Windows batch build script.

1. Download or clone this repository.
2. Make sure AutoCAD 2022 is installed locally.
3. Locate the AutoCAD 2022 installation directory.
4. Run `Build-AutoCAD2022.bat`.
5. The script attempts to locate the required AutoCAD managed assemblies and C# compiler.
6. If compilation succeeds, the resulting DLL will be generated in the project directory.

No Visual Studio IDE is required for the supplied batch build workflow. The required compiler and AutoCAD managed assemblies must, however, be available on the local machine.

### 5.2 Load into AutoCAD

1. Start AutoCAD 2022.
2. Enter `NETLOAD` in the command line.
3. Select the compiled `GeoProxy.dll`.
4. Enter one of the following commands:

```text
GPO
GTRIM
GEXTEND
```

## 6. Current Limitations

The current implementation has the following scope and limitations:

- Designed primarily for lightweight polylines (`LWPOLYLINE`), not general-purpose editing of all AutoCAD entity types.
- Geometric processing is limited to the WCS XY plane with a positive Z normal.
- `GTRIM` currently targets open polylines; closed target polylines are not supported.
- One target polyline is processed per command invocation. Multiple cutting or extension boundaries can be selected.
- Self-intersecting and overlapping boundary configurations may not produce reliable topological results.
- `GTRIM` may replace the original entity with multiple resulting entities. The original Handle, XData, extension dictionary and associative constraints are not guaranteed to be preserved. Basic display properties are inherited from the original entity.

GeoProxy is intended to address coordinate-related editing difficulties, not to replace the full functionality of AutoCAD's native editing tools.

## 7. Testing Status

The current source version is **V5.10**.

The implementation includes static source checks and logical tests of the trim interval-processing algorithm, including:

- Non-adjacent selected intervals.
- Adjacent selected intervals.
- Overlapping selected intervals.
- Selection of both ends.
- Selection covering the entire source curve.

These checks do not replace compilation and testing in AutoCAD.

**The current release has not yet been independently verified through a complete compile-and-run test in an AutoCAD 2022 environment.** Please test on copies of your drawings before using it on production files.

Suggested test cases:

1. A polyline located far from the WCS origin.
2. Multiple non-adjacent trim segments on the same polyline.
3. Adjacent trim segments and different selection orders.
4. Offset operations on both sides of a polyline.
5. Simultaneous extension of both endpoints.
6. Polylines containing both straight and arc segments.

Bug reports and reproducible test drawings are welcome.

## 8. Project Scope

GeoProxy was developed to address a specific but frustrating limitation encountered in practical CAD drafting workflows.

The intention is to provide a lightweight, inspectable and reusable solution for users who work with large-coordinate drawings and encounter unreliable native polyline editing behavior.

Feedback, issue reports and contributions from other AutoCAD users are welcome.
