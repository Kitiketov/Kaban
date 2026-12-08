.DEFAULT_GOAL := help

.PHONY: help init up down ps logs build test lint check-dotnet

COMPOSE ?= docker compose
SOLUTION := backend/Kaban.sln

ifeq ($(OS),Windows_NT)
DOTNET := dotnet.exe
else
DOTNET := dotnet
endif

help: ## Show available commands
	@echo Kaban development commands:
	@echo   make init    Create .env from .env.example
	@echo   make up      Build and start the application
	@echo   make down    Stop application containers
	@echo   make logs    Follow container logs
	@echo   make build   Build the backend solution
	@echo   make test    Run all tests
	@echo   make lint    Verify .NET code formatting

ifeq ($(OS),Windows_NT)

init: ## Create .env from .env.example
	@if exist .env (echo .env already exists. Keeping current configuration.) else if exist .env.example (copy .env.example .env) else (echo ERROR: .env.example not found. & exit /b 1)

check-dotnet:
	@where dotnet.exe >NUL 2>NUL || (echo ERROR: .NET SDK not found in PATH. & exit /b 1)
	@dotnet.exe --version

test: check-dotnet
	@set "DOTNET_BIN=dotnet.exe" && bash scripts/test.sh

else

init: ## Create .env from .env.example
	@if [ -f .env ]; then \
		echo ".env already exists. Keeping current configuration."; \
	elif [ -f .env.example ]; then \
		cp .env.example .env; \
		echo ".env created from .env.example."; \
	else \
		echo "ERROR: .env.example not found." >&2; \
		exit 1; \
	fi

check-dotnet:
	@command -v dotnet >/dev/null 2>&1 || { echo "ERROR: .NET SDK not found in PATH."; exit 1; }
	@dotnet --version

test: check-dotnet
	@DOTNET_BIN=dotnet bash scripts/test.sh

endif

up: init
	$(COMPOSE) up -d --build

down:
	$(COMPOSE) down

logs:
	$(COMPOSE) logs -f --tail=100

build: check-dotnet
	$(DOTNET) build $(SOLUTION)

lint: check-dotnet
	cd backend && $(DOTNET) format --verify-no-changes
