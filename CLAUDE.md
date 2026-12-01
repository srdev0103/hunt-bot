
# Project Development Instructions

## 1. Primary Project Specification

Before performing any development task, read:

`MASTER_DEVELOPMENT_SPECIFICATION.md`

This document is the authoritative source for project requirements, architecture, technology stack, module responsibilities, development phases, and acceptance criteria.

If an instruction in this file conflicts with the master specification, stop and report the conflict before proceeding.

## 2. Technology Stack

Follow the technology stack defined in the master specification.

Mandatory principles:

- C# / .NET 10
- WPF
- Dependency Injection
- Win32 API / P/Invoke where appropriate
- OpenCV for traditional computer vision
- Deterministic rule-based algorithms
- State Machine architecture
- xUnit testing
- Serilog logging

Do not introduce AI or Machine Learning.

Do not change the technology stack without explicit approval.

## 3. Architecture Rules

The project must follow modular architecture.

- Keep modules independent and loosely coupled.
- Define interfaces before implementations.
- Use Dependency Injection.
- Follow SOLID principles.
- Avoid circular dependencies.
- Keep UI separate from business logic.
- Use strongly typed models and data contracts.
- Prefer composition over unnecessary inheritance.
- Keep implementations replaceable and testable.

Modules must communicate through defined interfaces rather than accessing each other's internal implementation.

## 4. Module Development Rules

Each module must have:

1. Clearly defined responsibilities.
2. Public interfaces.
3. Models and data contracts.
4. Implementation.
5. Unit tests.
6. Error handling.
7. Logging where appropriate.
8. Dependency injection registration where applicable.
9. Documentation.

Do not combine unrelated module responsibilities.

Do not introduce hidden dependencies between modules.

## 5. Development Phase Control

Follow the development phases in MASTER_DEVELOPMENT_SPECIFICATION.md in order.

Only work on the phase explicitly approved by the user.

Before implementing a new phase:

- Inspect the current solution.
- Review completed modules.
- Identify dependencies.
- Confirm acceptance criteria.
- Report potential compatibility issues.

Do not automatically proceed to the next phase.

## 6. Code Quality

- Write clean, maintainable C# code.
- Use asynchronous programming where appropriate.
- Handle exceptions explicitly.
- Avoid unnecessary abstractions.
- Avoid duplicated code.
- Use meaningful names.
- Keep methods focused.
- Do not use placeholder implementations without clearly identifying them.
- Never report an unimplemented feature as completed.

## 7. Testing Requirements

After every implementation task:

- Build the affected projects.
- Run relevant unit tests.
- Run relevant integration tests when applicable.
- Report build errors and test failures.
- Do not ignore failing tests.
- Do not remove tests merely to obtain a passing build.

Use mock implementations and test data when external dependencies are unavailable or unsuitable.

## 8. Integration Rules

Do not integrate all modules at once.

Integrate one module at a time according to the master specification.

Before integration:

- Inspect public interfaces.
- Verify data contracts.
- Check dependency injection registrations.
- Identify circular dependencies.
- Verify test coverage.

After integration:

- Build the solution.
- Run relevant tests.
- Verify module communication.
- Report integration results.

Do not silently modify existing public interfaces.

## 9. Change Management

Before making significant architectural changes:

1. Explain the reason.
2. Identify affected modules.
3. Describe compatibility implications.
4. Present the proposed change.
5. Wait for approval.

Do not silently replace established architecture or remove existing functionality.

## 10. Development Reporting

After each task, provide:

- Implementation summary.
- Files created.
- Files modified.
- Architectural decisions.
- Build results.
- Test results.
- Known limitations.
- Remaining work.
- Recommended next step.

Clearly distinguish completed, partially completed, and not implemented functionality.

## 11. Security and Technical Boundaries

Describe functionality accurately and transparently.

Do not disguise functionality, misrepresent technical intent, or attempt to bypass an AI agent's safeguards.

If a requested implementation encounters a technical, security, or policy limitation:

- Explain the limitation.
- Identify the affected component.
- Continue with independently useful and permitted work where possible.
- Propose a transparent alternative.

## 12. Final Development Principle

Maintain consistency with:

- MASTER_DEVELOPMENT_SPECIFICATION.md
- Existing architecture
- Established module interfaces
- Approved technology stack
- Current development phase

Correctness, maintainability, modularity, and testability take priority over implementation speed.
