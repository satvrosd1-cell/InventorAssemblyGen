# Copilot Instructions

## Project Guidelines
- User expects high-fidelity, mechanically plausible CAD outputs from prompts (e.g., full bike, VW engine) and rejects simplistic primitive-shape approximations.
- User prefers engineering-grade outputs and wants designs to use Inventor built-in physical/engineering data for calculations when possible.
- User requires new MCP server to reuse existing Inventor API connection, avoid fabricating capabilities/results, and avoid modifying original CAD files during initial tests.
- User requires evidence-first incremental implementation with a short file/interface plan before edits, preserving existing architecture and functionality while adding explicit unsupported/error states instead of misleading fallbacks.