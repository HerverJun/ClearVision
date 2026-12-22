import type { Ref } from 'vue';
import {
  coerceGlobalVariableValue,
  normalizeGlobalVariableSchema,
  sameId,
} from '@/engine/features/global-variables/globalVariableStore.js';
import type {
  ParameterBindGlobalVariablePayload,
  ParameterCreateAndBindGlobalVariablePayload,
  ParameterUnbindGlobalVariablePayload,
} from '@/components/workspace/ParameterGlobalVarPopover.vue';
import { pushToast } from '@/lib/toast';
import { createClientUuid } from '@/lib/utils';
import {
  buildDefaultVariableName,
  inferVariableTypeForParameter,
  type GlobalVariableItem,
  type GlobalVariableTargetBinding,
  type ProjectGlobalVariableSchema,
} from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

export interface CanvasHostBindingAdapter {
  serializeFlow(): ProjectFlowData | null;
  patchNodeParameters(nodeId: string, patch: Record<string, unknown>, definitions?: Record<string, unknown>[]): boolean;
  setGlobalVariableSchema(schema: Record<string, unknown> | null): void;
}

export interface WorkspaceBindingStoreAdapter {
  readonly currentProject: { globalVariables?: Record<string, unknown> } | null;
  setGlobalVariables(schema: Record<string, unknown> | null): void;
  markDirty(): void;
}

export function useWorkspaceGlobalVariableBindings(options: {
  canvasHostRef: Ref<CanvasHostBindingAdapter | null>;
  workspace: WorkspaceBindingStoreAdapter;
  isReadOnly: Ref<boolean>;
  resolveParameterDefinitions: (nodeId: string) => Record<string, unknown>[] | undefined;
  onOpenGlobalVariablesDialog: (variableId?: string | null) => void;
}) {
  function commitSchema(schema: ProjectGlobalVariableSchema): void {
    const plain = schema as unknown as Record<string, unknown>;
    options.canvasHostRef.value?.setGlobalVariableSchema(plain);
    options.workspace.setGlobalVariables(plain);
  }

  function findParameterIdInFlow(nodeId: string, parameterName: string): string {
    const operators = options.canvasHostRef.value?.serializeFlow()?.operators ?? [];
    const op = operators.find((o) => sameId(o.id ?? o.Id, nodeId));
    const params = op ? (op.parameters ?? op.Parameters) : null;
    if (!Array.isArray(params)) return '';
    const matched = params.find((p) => {
      if (!p || typeof p !== 'object') return false;
      const rec = p as Record<string, unknown>;
      return String(rec.name ?? rec.Name ?? '').trim().toLowerCase() === parameterName.trim().toLowerCase();
    }) as Record<string, unknown> | undefined;
    return String(matched?.id ?? matched?.Id ?? '').trim();
  }

  function ensureStableParameterId(nodeId: string, parameterId: string | undefined, parameterName: string, currentValue: unknown): string {
    const existingInNode = findParameterIdInFlow(nodeId, parameterName);
    if (existingInNode) return existingInNode;

    const defs = options.resolveParameterDefinitions(nodeId);
    options.canvasHostRef.value?.patchNodeParameters(nodeId, { [parameterName]: currentValue }, defs);
    const createdInNode = findParameterIdInFlow(nodeId, parameterName);
    if (createdInNode) return createdInNode;
    return String(parameterId ?? '').trim() || createClientUuid();
  }

  function handleApplyGlobalVariables(schema: ProjectGlobalVariableSchema): void {
    commitSchema(schema);
    pushToast('已应用到工程草稿，请保存生效', 'success', 2500);
  }

  function cleanBindingsForTemplateFlow(clonedFlow: ProjectFlowData): number {
    const existingGv = options.workspace.currentProject?.globalVariables;
    if (!existingGv) {
      options.workspace.markDirty();
      return 0;
    }
    const normalized = normalizeGlobalVariableSchema(existingGv);
    const nextOpIds = new Set(
      (clonedFlow.operators ?? []).map((op) => String(op.id ?? '').toLowerCase()).filter(Boolean)
    );
    const keptSources = normalized.sourceBindings.filter((b) => nextOpIds.has(b.operatorId.toLowerCase()));
    const keptTargets = normalized.targetBindings.filter((b) => nextOpIds.has(b.operatorId.toLowerCase()));
    const removedBindings =
      (normalized.sourceBindings.length - keptSources.length) +
      (normalized.targetBindings.length - keptTargets.length);

    if (removedBindings > 0) {
      commitSchema({ ...normalized, sourceBindings: keptSources, targetBindings: keptTargets });
    } else {
      options.workspace.markDirty();
    }
    return removedBindings;
  }

  function upsertTargetBinding(
    normalized: ProjectGlobalVariableSchema,
    nextBinding: GlobalVariableTargetBinding
  ): ProjectGlobalVariableSchema {
    const filteredTargets = normalized.targetBindings.filter((b) => {
      if (!sameId(b.operatorId, nextBinding.operatorId)) return true;
      if (b.parameterId && nextBinding.parameterId && sameId(b.parameterId, nextBinding.parameterId)) return false;
      return b.parameterName.trim().toLowerCase() !== nextBinding.parameterName.trim().toLowerCase();
    });
    return normalizeGlobalVariableSchema({
      ...normalized,
      targetBindings: [...filteredTargets, nextBinding],
    });
  }

  function handleBindGlobalVariable(payload: ParameterBindGlobalVariablePayload): void {
    if (options.isReadOnly.value) return;
    const normalized = normalizeGlobalVariableSchema(options.workspace.currentProject?.globalVariables);
    const variable = normalized.variables.find((v) => sameId(v.id, payload.variableId));
    if (!variable) return;

    const stableParameterId = ensureStableParameterId(
      payload.nodeId,
      payload.parameterId,
      payload.parameterName,
      payload.parameterValue
    );

    const existing = normalized.targetBindings.find(
      (b) =>
        sameId(b.operatorId, payload.nodeId) &&
        ((b.parameterId && sameId(b.parameterId, stableParameterId)) ||
          b.parameterName.trim().toLowerCase() === payload.parameterName.trim().toLowerCase())
    );

    const nextBinding: GlobalVariableTargetBinding = {
      id: existing?.id || createClientUuid(),
      variableId: variable.id,
      operatorId: payload.nodeId,
      parameterId: stableParameterId,
      operatorName: payload.operatorName,
      parameterName: payload.parameterName,
      conversionMode: payload.conversionMode,
      expression: existing && sameId(existing.variableId, variable.id) ? existing.expression : '',
    };

    commitSchema(upsertTargetBinding(normalized, nextBinding));
    pushToast(`已将参数「${payload.parameterName}」绑定到全局变量「${variable.displayName || variable.name}」`, 'success', 2200);
  }

  function handleUnbindGlobalVariable(payload: ParameterUnbindGlobalVariablePayload): void {
    if (options.isReadOnly.value) return;
    const normalized = normalizeGlobalVariableSchema(options.workspace.currentProject?.globalVariables);
    const nextTargets = normalized.targetBindings.filter((b) => {
      if (payload.bindingId && sameId(b.id, payload.bindingId)) return false;
      if (!sameId(b.operatorId, payload.nodeId)) return true;
      if (payload.parameterId && b.parameterId && sameId(b.parameterId, payload.parameterId)) return false;
      return b.parameterName.trim().toLowerCase() !== payload.parameterName.trim().toLowerCase();
    });
    if (nextTargets.length === normalized.targetBindings.length) return;
    commitSchema(normalizeGlobalVariableSchema({ ...normalized, targetBindings: nextTargets }));
    pushToast(`已解除参数「${payload.parameterName}」的全局变量绑定`, 'info', 2000);
  }

  function handleCreateAndBindGlobalVariable(payload: ParameterCreateAndBindGlobalVariablePayload): void {
    if (options.isReadOnly.value) return;
    const normalized = normalizeGlobalVariableSchema(options.workspace.currentProject?.globalVariables);
    const valueType = inferVariableTypeForParameter(payload.parameterDataType || payload.parameterKind);
    const name = buildDefaultVariableName(
      payload.parameterName,
      normalized.variables.map((v) => v.name)
    );
    const coerced = coerceGlobalVariableValue(valueType, payload.parameterValue);
    const fallbackInitial = valueType === 'Int64' ? '0' : valueType === 'Double' ? 0 : valueType === 'Boolean' ? false : '';

    const created: GlobalVariableItem = {
      id: createClientUuid(),
      name,
      displayName: payload.parameterDisplayName || name,
      description: '',
      valueType,
      initialValue: coerced.ok ? coerced.value : fallbackInitial,
      min: null,
      max: null,
      manualWriteAllowed: true,
      includeInResultMetadata: false,
      order: normalized.variables.length,
    };

    const stableParameterId = ensureStableParameterId(
      payload.nodeId,
      payload.parameterId,
      payload.parameterName,
      payload.parameterValue
    );

    const nextBinding: GlobalVariableTargetBinding = {
      id: createClientUuid(),
      variableId: created.id,
      operatorId: payload.nodeId,
      parameterId: stableParameterId,
      operatorName: payload.operatorName,
      parameterName: payload.parameterName,
      conversionMode: 'Exact',
      expression: '',
    };

    const withVar: ProjectGlobalVariableSchema = {
      ...normalized,
      variables: [...normalized.variables, created],
    };
    commitSchema(upsertTargetBinding(withVar, nextBinding));
    pushToast(`已新建全局变量「${created.displayName}」并绑定到「${payload.parameterName}」`, 'success', 2600);
  }

  function handleOpenGlobalVariables(variableId: string): void {
    options.onOpenGlobalVariablesDialog(variableId || null);
  }

  return {
    handleApplyGlobalVariables,
    cleanBindingsForTemplateFlow,
    handleBindGlobalVariable,
    handleUnbindGlobalVariable,
    handleCreateAndBindGlobalVariable,
    handleOpenGlobalVariables,
  };
}
