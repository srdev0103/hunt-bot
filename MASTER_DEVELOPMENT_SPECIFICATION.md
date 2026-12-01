
# MASTER DEVELOPMENT SPECIFICATION

# Lineage Classic Auto-Hunting Windows Application

## 1. PROJECT OVERVIEW

Build a modular Windows desktop application using C# and .NET 10.

The application should provide a simple Windows interface and an independently modular automation architecture.

The development approach must prioritize:

- Modular architecture.
- Independent functionality.
- Maintainable code.
- Deterministic algorithms.
- Reliable game state management.
- Rule-based decision making.
- Minimal and clean UI/UX.
- Incremental implementation and testing.

No AI or Machine Learning is required.

The application must be designed so that each major component can be developed, tested, maintained, and improved independently.

---

## 2. TECHNOLOGY STACK

| Area                 | Technology                               |
| -------------------- | ---------------------------------------- |
| Programming Language | C#                                       |
| Runtime              | .NET 10                                  |
| Desktop UI           | WPF                                      |
| Windows Integration  | Win32 API / P/Invoke                     |
| Process Monitoring   | Windows Process API                      |
| Memory Inspection    | C# / Windows Process APIs                |
| Image Processing     | OpenCV                                   |
| Game State Engine    | C#                                       |
| Detection Algorithms | Traditional Computer Vision              |
| Decision Engine      | Rule-based Algorithms                    |
| Hunting Logic        | State Machine                            |
| Dependency Injection | Microsoft.Extensions.DependencyInjection |
| Logging              | Serilog                                  |
| Unit Testing         | xUnit                                    |

Do not introduce alternative technologies without approval.

### 2.1 Mandatory Core Technology & Functional Requirements

These requirements are mandatory and must be preserved throughout development.

#### A. Windows Process Inspection

Responsibilities:

- Game process identification.
- Game process monitoring.
- Process lifecycle management.
- Process availability detection.
- Process status reporting.
- Process error handling.

Technology:

- Windows Process API.
- C#.

#### B. Memory Inspection

Responsibilities:

- Memory inspection abstraction.
- Game-state data acquisition interface.
- Data reading and validation.
- Data structure management.
- Error and access failure handling.
- Memory data provider integration.

Memory Inspection must be an independent component, not mixed directly into the Hunting Engine.

Technology:

- C#.
- Windows Process APIs.

#### C. Win32 API

Responsibilities:

- Windows window identification.
- Window tracking.
- Window information management.
- Keyboard input abstraction.
- Mouse input abstraction.
- Windows-level integration.

Technology:

- Win32 API.
- P/Invoke.

#### D. OpenCV

Responsibilities:

- Auxiliary screen analysis.
- Visual object detection.
- Monster position estimation.
- Image comparison.
- Template matching.
- Visual state verification.

OpenCV is supplementary to the Game State Provider and must not become the only source of game-state information.

#### E. State Machine

Responsibilities:

- Hunting status management.
- Hunting lifecycle management.
- State transition validation.
- Pause and resume management.
- Error recovery.
- Stop and shutdown management.

#### F. Rule-based Engine

Responsibilities:

- Target selection.
- Target priority evaluation.
- Distance evaluation.
- Action determination.
- Target switching decisions.
- Hunting behavior decisions.

No AI or Machine Learning.

### 2.2 Core Functional Requirements

The following functionality must be implemented as independent modules:

1. Game Process & Memory Inspection.
2. Game State Provider.
3. Monster Detection.
4. Monster Tracking.
5. Target Selection.
6. Hunting State Machine.
7. Keyboard Automation.
8. Mouse Automation.

These functions must remain separate and communicate through well-defined interfaces.

### 2.3 Architecture Priority

The intended system responsibility is:

1. Windows Process API provides process information.
2. Memory Inspection provides an independent game-state acquisition mechanism.
3. Game State Provider centralizes available game-state information.
4. OpenCV provides supplementary visual analysis.
5. Monster Detection identifies available monster information.
6. Monster Tracking maintains monster tracking data.
7. Rule-based Engine determines targets and actions.
8. Hunting State Machine coordinates hunting behavior.
9. Automation Engine manages input execution.

---

## 3. ARCHITECTURE PRINCIPLES

1. Every major function must be an independent module.
2. Use a loosely coupled architecture.
3. Define interfaces before concrete implementations.
4. Apply Dependency Injection.
5. Keep UI independent from business logic.
6. Keep modules independently testable.
7. Use deterministic algorithms.
8. Avoid unnecessary dependencies.
9. Use mock implementations when real data is unavailable.
10. Maintain existing functionality when adding features.
11. Do not introduce AI or Machine Learning.
12. Keep the solution buildable throughout development.
13. Avoid tightly coupling Memory Inspection and OpenCV.
14. Keep Game State Provider as the centralized state management layer.
15. Use asynchronous operations where appropriate.

---

## 4. SYSTEM ARCHITECTURE

The application consists of the following independent modules.

### Module 1: Core Application

Responsibilities:

- Application Manager.
- Application Lifecycle.
- Configuration Manager.
- Dependency Injection.
- Module Registration.
- Application Settings.
- Application Startup and Shutdown.

### Module 2: Windows Integration

Responsibilities:

- Windows Process Monitor.
- Game Process Identification.
- Window Tracker.
- Window Information Provider.
- Window Status Monitoring.
- Win32 API Integration.

### Module 3: Memory Inspection

Responsibilities:

- Memory Inspection Interface.
- Process Memory Provider.
- Memory Data Reader.
- Data Validation.
- Data Structure Management.
- Memory Inspection Error Handling.

Keep Memory Inspection independent from the Game State Provider implementation.

### Module 4: Game State Provider

Responsibilities:

- Game State Interface.
- Game State Models.
- Process-based Data Provider Interface.
- Memory-based Data Provider Interface.
- Screen-analysis Data Provider Interface.
- State Data Management.
- State Update Management.
- State Validation.
- Mock Game State Provider.

The Game State Provider must centralize information from available data providers.

It must not depend directly on a specific memory-reading implementation or image-processing implementation.

### Module 5: Detection Engine

Responsibilities:

- Monster Detection.
- Monster Identification.
- Monster Position Detection.
- Detection Result Management.
- Visual Detection Support.

Technology:

- OpenCV.
- Traditional Computer Vision.
- Deterministic Algorithms.

### Module 6: Monster Tracking Engine

Responsibilities:

- Monster Position Tracking.
- Monster Identity Tracking.
- Monster State Tracking.
- Tracking Data Management.
- Tracking Update Management.
- Tracking Consistency.

### Module 7: Decision Engine

Responsibilities:

- Rule-based Engine.
- Target Selection.
- Target Priority Rules.
- Distance Evaluation.
- Action Determination.
- Target Switching Logic.
- Target Selection Validation.

The Decision Engine must use available Game State and Monster Tracking information.

### Module 8: Hunting Engine

Responsibilities:

- Hunting State Machine.
- Hunting Lifecycle Management.
- State Transition Management.
- Hunting Behavior Coordination.
- Error Recovery.
- Pause and Resume Management.

Required states:

- Idle.
- Searching.
- Targeting.
- Attacking.
- Recovery.
- Paused.
- Stopped.
- Error.

### Module 9: Automation Engine

Responsibilities:

- Input Controller.
- Keyboard Controller.
- Mouse Controller.
- Action Execution Management.
- Execution Status Management.
- Start / Pause / Resume / Stop Control.
- Cancellation Management.
- Resource Management.

Technology:

- C#.
- Win32 API.
- P/Invoke.

### Module 10: Logging & Monitoring

Responsibilities:

- Activity Logger.
- Error Logger.
- Runtime Status Monitoring.
- Hunting Statistics.
- Performance Monitoring.
- Diagnostic Information.

### Module 11: UI Dashboard

Responsibilities:

- Main Dashboard.
- Hunting Status Indicator.
- Start / Pause / Resume / Stop Controls.
- Current Target Display.
- Monster Kill Counter.
- Runtime Duration.
- Activity Log.
- Settings Panel.
- Dark / Light Theme.

---

## 5. MODULE COMMUNICATION

All modules must communicate through well-defined interfaces.

Requirements:

- Use Dependency Injection.
- Avoid unnecessary direct dependencies.
- Use events or messaging for status updates.
- Keep UI independent from internal engine implementations.
- Use asynchronous operations where appropriate.
- Support cancellation and graceful shutdown.
- Handle errors without crashing unrelated modules.
- Keep module responsibilities clearly separated.

### 5.1 Intended Data Flow

Windows Integration
        |
        v
Memory Inspection
        |
        v
Game State Provider
        |
        +----------------------+
        |                      |
        v                      v
Detection Engine          Game State Data
        |                      |
        v                      |
Monster Tracking Engine <------+
        |
        v
Decision Engine
        |
        v
Hunting State Machine
        |
        v
Automation Engine

OpenCV provides supplementary visual information to the Detection Engine and Game State Provider.

Logging & Monitoring observes all application modules.

UI Dashboard communicates with application services rather than directly controlling individual internal modules.

### 5.2 Interface-Based Communication

Use interfaces for major components.

Examples:

- IProcessMonitor
- IWindowTracker
- IMemoryInspector
- IGameStateProvider
- IMonsterDetector
- IMonsterTracker
- ITargetSelector
- IHuntingEngine
- IInputController
- IActivityLogger

Use these as architectural examples. Add or refine interfaces when implementation requires them.

---

## 6. UI/UX REQUIREMENTS

The interface must be minimal, clean, compact, and easy to operate.

### 6.1 Main Dashboard

Application Title:

Lineage Classic Hunter

Display:

- Application Status.
- Hunting Status.
- Current Target.
- Monster Kill Count.
- Runtime Duration.
- Recent Activity Log.

### 6.2 Main Controls

Start:

- Start the hunting process.

Pause:

- Temporarily suspend hunting.
- Preserve the information needed for safe resumption.

Resume:

- Continue hunting after pausing.

Stop:

- Stop all automation activities.
- Cancel active operations.
- Release resources.

### 6.3 Additional Controls

- Settings.
- Dark / Light Theme.
- Application Status.
- Window Selection.

### 6.4 Design Principles

- Simple Windows utility-style interface.
- Small and compact window.
- Clear visual hierarchy.
- Minimal navigation.
- Easy-to-understand status indicators.
- No unnecessary visual elements.
- Advanced settings in a separate panel.
- Responsive UI without blocking the main thread.

---

## 7. STATE MANAGEMENT

The Hunting Engine must own the hunting state machine.

### 7.1 Required States

- Idle.
- Searching.
- Targeting.
- Attacking.
- Recovery.
- Paused.
- Stopped.
- Error.

### 7.2 Expected State Transitions

Idle → Searching

Searching → Targeting

Targeting → Attacking

Attacking → Recovery

Recovery → Searching

Any active state → Paused

Paused → Previous Active State

Any active state → Stopped

Any active state → Error

### 7.3 State Management Requirements

- Validate state transitions.
- Prevent invalid operations.
- Prevent duplicate execution.
- Support cancellation.
- Preserve required state information during pause.
- Release resources after stop.
- Handle errors safely.
- Report state changes to the UI.

---

## 8. DEVELOPMENT PHASES

Development must follow this order.

### Phase 1: Project Foundation

- Create solution structure.
- Configure .NET 10.
- Create WPF application.
- Configure Dependency Injection.
- Implement Core Application Manager.
- Establish module interfaces.
- Set up basic logging.
- Create basic Dashboard.
- Establish unit testing foundation.

### Phase 2: Windows Integration

- Implement Process Monitor.
- Implement Game Process Identification.
- Implement Window Tracker.
- Add process and window status reporting.
- Add error handling.

### Phase 3: Memory Inspection

- Establish Memory Inspection interfaces.
- Implement process memory inspection abstraction.
- Implement data reader interfaces.
- Add data validation.
- Add error handling.
- Add mock memory data provider for testing.

### Phase 4: Game State Foundation

- Implement Game State Provider interface.
- Create Game State Models.
- Integrate available data provider interfaces.
- Implement mock data provider.
- Add state validation.
- Establish centralized state management.

### Phase 5: Detection & Tracking

- Implement Detection Engine interfaces.
- Integrate OpenCV.
- Implement Monster Detection.
- Implement Monster Tracking.
- Add test data and validation.

### Phase 6: Decision Engine

- Implement Rule-based Engine.
- Implement Target Selection.
- Implement target priority rules.
- Implement distance evaluation.
- Implement action determination.
- Test target switching.

### Phase 7: Hunting Engine

- Implement Hunting State Machine.
- Implement state transitions.
- Implement lifecycle management.
- Implement pause and resume.
- Test all supported transitions.

### Phase 8: Automation Engine

- Implement input abstraction.
- Implement keyboard controller.
- Implement mouse controller.
- Implement action execution management.
- Implement cancellation.
- Integrate Start / Pause / Resume / Stop controls.

### Phase 9: UI Dashboard

- Complete Dashboard layout.
- Connect UI to application services.
- Add status indicators.
- Add activity logs.
- Add Settings Panel.
- Add Dark / Light Theme.

### Phase 10: Integration & Testing

- Unit test individual modules.
- Integration test module communication.
- Validate state transitions.
- Test error handling.
- Test resource management.
- Validate application performance.
- Verify complete application lifecycle.

---

## 9. CODE QUALITY REQUIREMENTS

- Follow SOLID principles.
- Use clear naming conventions.
- Avoid unnecessary code duplication.
- Keep methods small and focused.
- Use interfaces for external dependencies.
- Apply proper exception handling.
- Use structured logging.
- Document important architectural decisions.
- Include unit tests for business logic.
- Do not leave unfinished placeholder implementations without documenting them.
- Use cancellation tokens for long-running operations.
- Avoid blocking the UI thread.
- Keep configuration separate from implementation.
- Maintain consistent code formatting.

---

## 10. AI CODING AGENT INSTRUCTIONS

The AI coding agent must follow these rules:

1. Read this entire specification before development.
2. Do not change the agreed technology stack.
3. Do not redesign the architecture without approval.
4. Implement only the currently requested phase.
5. Do not skip development phases.
6. Do not implement multiple major modules simultaneously.
7. Build and test after each module.
8. Preserve existing working functionality.
9. Report completed files and implementation details.
10. Report build and test results.
11. Identify missing dependencies and blockers.
12. Wait for approval before proceeding to the next phase.
13. Do not silently remove or rename requirements.
14. Do not replace Memory Inspection with OpenCV.
15. Do not replace the Rule-based Engine with AI or Machine Learning.
16. Keep all major modules independently testable.
17. Use mock implementations when actual data providers are not yet available.
18. Explain architectural changes before implementing them.

If a requested implementation is not supported, explain the technical limitation and propose an independently testable alternative.

---

## 11. INITIAL DEVELOPMENT TASK

Start with Phase 1 only.

Implement:

1. Solution and project structure.
2. .NET 10 WPF application.
3. Core Application Manager.
4. Dependency Injection.
5. Initial module interfaces.
6. Basic Main Dashboard.
7. Basic application logging.
8. Unit testing foundation.

### Acceptance Criteria

- Solution builds successfully.
- Application launches successfully.
- Dashboard displays correctly.
- Dependency Injection works.
- Application lifecycle works.
- Logging works.
- Unit tests pass.
- Project structure supports all subsequent modules.
- No future-phase functionality is implemented prematurely.

Do not start Phase 2 until Phase 1 is completed, tested, and approved.

---

## 12. FINAL PROJECT OBJECTIVE

Deliver a maintainable, modular Windows desktop application with:

- A clean and minimal user interface.
- Independent Game Process & Memory Inspection.
- Centralized Game State Provider.
- OpenCV-based supplementary visual analysis.
- Monster Detection and Tracking.
- Rule-based Target Selection and Action Determination.
- Reliable Hunting State Machine.
- Keyboard and Mouse Automation.
- Configurable Start / Pause / Resume / Stop controls.
- Logging and Runtime Monitoring.
- Consistent C# / .NET architecture.

The entire application must remain modular, testable, maintainable, and extensible throughout development.

The original technology stack and core functional requirements must remain the foundation of the project.

END OF MASTER DEVELOPMENT SPECIFICATION

## 13. Module Integration & System Validation

### 13.1 Integration Principles

All modules must be developed and tested independently before full system integration.

Integration must follow the predefined architecture, module interfaces, data contracts, and dependency rules.

Modules must communicate through interfaces rather than directly accessing another module's internal implementation.

### 13.2 Module Integration Requirements

Before a module can be integrated, it must provide:

- Public interfaces
- Completed implementation
- Unit tests
- Defined input/output data contracts
- Error handling and logging
- Dependency injection registration where applicable

### 13.3 Integration Order

Integration must follow this sequence:

1. Core Application and Dependency Injection
2. Windows Integration
3. Memory Inspection
4. Game State Provider
5. Detection Engine
6. Monster Tracking Engine
7. Decision Engine
8. Hunting State Machine
9. Automation Engine
10. Logging and Monitoring
11. UI Dashboard
12. Full System Integration Testing

### 13.4 Integration Testing

After integrating each module:

- Verify interface compatibility.
- Verify data flow between connected modules.
- Verify dependency injection configuration.
- Run existing unit tests.
- Run integration tests.
- Test error handling and recovery.
- Verify application stability.

Do not proceed to the next integration stage until the current stage passes its acceptance criteria.

### 13.5 Mock Implementations

Use mock implementations and test data when a real external dependency is unavailable or unsuitable for testing.

The system must support testing modules without requiring every other module to be running.

### 13.6 Final System Validation

Before declaring the project complete:

- All modules must be integrated.
- All module interfaces must be compatible.
- All unit and integration tests must pass.
- Application startup and shutdown must work correctly.
- Logging and error reporting must work.
- UI must display actual application service states.
- No unexpected circular dependencies may exist.
- Architecture and documentation must reflect the final implementation.

### 13.7 AI Coding Agent Integration Instructions

AI coding agents must not independently redesign the architecture during integration.

Before integrating a module, inspect its interfaces, implementation, tests, and dependencies.

Report compatibility problems before modifying module contracts.

Do not silently change public interfaces or remove existing functionality.

Integrate one module at a time and report build and test results after each stage.
