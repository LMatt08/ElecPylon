# Makefile — BaslerScopeViewer (Windows / x64 strict)

DOTNET   ?= "C:\Program Files\dotnet\dotnet.exe"
SLN      := BaslerScopeViewer.sln
APP_PROJ := src\BaslerScope.App\BaslerScope.App.csproj
CONFIG   ?= Debug
PLATFORM := x64
ARGS     ?=

.DEFAULT_GOAL := help
.PHONY: help build test run run-mock clean

help:
	@echo Targets disponibles :
	@echo   make build      - Compile la solution en $(PLATFORM) ($(CONFIG))
	@echo   make test       - Compile puis execute les tests unitaires Core
	@echo   make run        - Lance BaslerScope.App (surcharge : ARGS=--mock)
	@echo   make run-mock   - Lance BaslerScope.App en mode simulation --mock
	@echo   make clean      - Nettoie les sorties de build
	@echo Options : CONFIG=Release  DOTNET=dotnet

build:
	$(DOTNET) build $(SLN) -c $(CONFIG) -p:Platform=$(PLATFORM)

test: build
	$(DOTNET) test $(SLN) -c $(CONFIG) -p:Platform=$(PLATFORM) --no-build --verbosity normal

run:
	$(DOTNET) run --project $(APP_PROJ) -c $(CONFIG) -p:Platform=$(PLATFORM) $(if $(ARGS),-- $(ARGS),)

run-mock:
	$(DOTNET) run --project $(APP_PROJ) -c $(CONFIG) -p:Platform=$(PLATFORM) -- --mock

clean:
	$(DOTNET) clean $(SLN) -c $(CONFIG) -p:Platform=$(PLATFORM)
