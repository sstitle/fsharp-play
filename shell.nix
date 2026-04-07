{ pkgs, ... }:
pkgs.mkShell {
  buildInputs = with pkgs; [
    # Core tools
    dotnet-sdk
    git
    mask
    nix-unit
  ];

  shellHook = ''
    echo "🚀 Development environment loaded!"
    echo "Available tools:"
    echo "  - mask: Task runner"
    echo ""
    echo "Run 'mask --help' to see available tasks."
    echo "Run 'nix fmt' to format all files."
  '';
}
