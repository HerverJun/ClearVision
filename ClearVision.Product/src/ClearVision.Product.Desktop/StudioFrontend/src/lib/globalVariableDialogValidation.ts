import {
  isVariableCompatibleWithDataType,
  normalizeGlobalVariableSchema,
  sameId,
  serializeVariableDraft,
} from '@/engine/features/global-variables/globalVariableStore.js';
import {
  isFloatPortType,
  isSourcePortCompatible,
  resolveFlowTargetParameter,
  type FlowOutputPortCandidate,
  type GlobalVariableDraft,
  type GlobalVariableFieldErrors,
  type GlobalVariableItem,
  type GlobalVariableSourceBinding,
  type GlobalVariableTargetBinding,
  type ProjectGlobalVariableSchema,
} from '@/types/globalVariables';
import type { ProjectFlowData } from '@/types/studio';

export type VariableHealthLevel = 'ok' | 'warn' | 'error';

export function buildTargetConflictVarIds(targetBindings: GlobalVariableTargetBinding[]): Set<string> {
  const groups = new Map<string, GlobalVariableTargetBinding[]>();
  for (const b of targetBindings) {
    const key = `${b.operatorId.toLowerCase()}::${(b.parameterId || b.parameterName).toLowerCase()}`;
    groups.set(key, [...(groups.get(key) ?? []), b]);
  }
  const conflictIds = new Set<string>();
  for (const list of groups.values()) {
    if (list.length > 1) {
      for (const item of list) conflictIds.add(item.variableId.toLowerCase());
    }
  }
  return conflictIds;
}

export function computeVariableHealthMap(options: {
  variables: GlobalVariableDraft[];
  sourceBindings: GlobalVariableSourceBinding[];
  targetBindings: GlobalVariableTargetBinding[];
  outputPorts: FlowOutputPortCandidate[];
  flow: ProjectFlowData | null;
  hasFlowOps: boolean;
  errorsByVariableId: Record<string, GlobalVariableFieldErrors>;
}): Map<string, VariableHealthLevel> {
  const conflictIds = buildTargetConflictVarIds(options.targetBindings);
  const map = new Map<string, VariableHealthLevel>();

  for (const v of options.variables) {
    const key = v.id.toLowerCase();
    if (Object.keys(options.errorsByVariableId[v.id] ?? {}).length > 0 || conflictIds.has(key)) {
      map.set(key, 'error');
      continue;
    }
    if (!options.hasFlowOps) {
      map.set(key, 'ok');
      continue;
    }

    let level: VariableHealthLevel = 'ok';
    const source = options.sourceBindings.find((b) => sameId(b.variableId, v.id));
    if (source) {
      const nested = source.resultPathVersion === 1 && Boolean(source.resultPath) && source.resultPath !== '$';
      const rawPort = options.outputPorts.find(
        (p) => sameId(p.operatorId, source.operatorId) && sameId(p.outputPortId, source.outputPortId)
      );
      if (!rawPort || (!nested && !isSourcePortCompatible(v.valueType, rawPort.dataType, source.conversionMode))) {
        level = 'warn';
      }
    }

    if (level === 'ok') {
      for (const tb of options.targetBindings) {
        if (!sameId(tb.variableId, v.id)) continue;
        const resolved = resolveFlowTargetParameter(options.flow, tb.operatorId, tb.parameterId, tb.parameterName);
        if (!resolved.exists || !isVariableCompatibleWithDataType(v.valueType, resolved.dataType, tb.conversionMode)) {
          level = 'warn';
          break;
        }
      }
    }
    map.set(key, level);
  }
  return map;
}

export type ValidateDialogDraftResult =
  | { ok: true; schema: ProjectGlobalVariableSchema }
  | { ok: false; errorsByVariableId: Record<string, GlobalVariableFieldErrors>; firstInvalidId: string; summaryError: string };

export function validateGlobalVariableDialogDraft(options: {
  schemaVersion: string;
  variables: GlobalVariableDraft[];
  sourceBindings: GlobalVariableSourceBinding[];
  targetBindings: GlobalVariableTargetBinding[];
  outputPorts: FlowOutputPortCandidate[];
  flow: ProjectFlowData | null;
  hasFlowOps: boolean;
}): ValidateDialogDraftResult {
  const nextErrors: Record<string, GlobalVariableFieldErrors> = {};
  const serializedVariables: GlobalVariableItem[] = [];
  const peerSchema = {
    schemaVersion: options.schemaVersion,
    variables: options.variables.map((v) => ({ id: v.id, name: v.name.trim(), valueType: v.valueType })),
    sourceBindings: [],
    targetBindings: [],
  };
  const addError = (varId: string, field: keyof GlobalVariableFieldErrors, msg: string) => {
    nextErrors[varId] = { ...(nextErrors[varId] ?? {}), [field]: msg };
  };

  for (let i = 0; i < options.variables.length; i += 1) {
    const draft = { ...options.variables[i]!, order: i };
    const res = serializeVariableDraft(draft, peerSchema, { id: draft.id });
    if (!res.ok || !res.variable) {
      nextErrors[draft.id] = { ...(nextErrors[draft.id] ?? {}), ...res.errors };
    } else {
      serializedVariables.push(res.variable);
    }
  }

  const varById = new Map(options.variables.map((v) => [v.id.toLowerCase(), v]));
  const activeSources = options.sourceBindings.filter((b) => varById.has(b.variableId.toLowerCase()));
  const activeTargets = options.targetBindings.filter((b) => varById.has(b.variableId.toLowerCase()));

  const sourceCounts = new Map<string, number>();
  for (const b of activeSources) {
    const key = b.variableId.toLowerCase();
    sourceCounts.set(key, (sourceCounts.get(key) ?? 0) + 1);
    const variable = varById.get(key);
    if (!variable) continue;
    if ((sourceCounts.get(key) ?? 0) > 1) {
      addError(variable.id, 'sourceBinding', '同一变量存在冲突的重复来源绑定，请重新选择或清除。');
      continue;
    }
    const nested = b.resultPathVersion === 1 && Boolean(b.resultPath) && b.resultPath !== '$';
    if (options.hasFlowOps) {
      const port = options.outputPorts.find(
        (p) => sameId(p.operatorId, b.operatorId) && sameId(p.outputPortId, b.outputPortId)
      );
      if (!port) {
        addError(variable.id, 'sourceBinding', '关联的算子或输出端口已不存在，请清除或重新选择。');
        continue;
      }
      if (!nested && !isSourcePortCompatible(variable.valueType, port.dataType, b.conversionMode)) {
        const msg =
          variable.valueType === 'Int64' && isFloatPortType(port.dataType) && b.conversionMode === 'Exact'
            ? '整数变量绑定小数输出端口时必须选择显式取整转换模式（不能为 Exact）。'
            : '来源输出端口类型与变量类型不兼容，请清除或重新选择。';
        addError(variable.id, 'sourceBinding', msg);
      }
    }
  }

  const targetGroups = new Map<string, GlobalVariableTargetBinding[]>();
  for (const b of activeTargets) {
    const key = `${b.operatorId.toLowerCase()}::${b.parameterId.toLowerCase()}`;
    targetGroups.set(key, [...(targetGroups.get(key) ?? []), b]);
  }
  for (const group of targetGroups.values()) {
    if (group.length > 1) {
      for (const b of group) {
        const v = varById.get(b.variableId.toLowerCase());
        if (v) addError(v.id, 'targetBindings', '存在目标参数绑定冲突：同一算子参数只能绑定一个全局变量，请解绑冲突项。');
      }
    }
  }

  if (options.hasFlowOps) {
    for (const b of activeTargets) {
      const v = varById.get(b.variableId.toLowerCase());
      if (!v) continue;
      const info = resolveFlowTargetParameter(options.flow, b.operatorId, b.parameterId, b.parameterName);
      if (!info.exists) {
        addError(v.id, 'targetBindings', '关联的目标算子或参数已不存在，请先解绑失效项。');
      } else if (!isVariableCompatibleWithDataType(v.valueType, info.dataType, b.conversionMode)) {
        addError(v.id, 'targetBindings', '目标参数类型与当前变量类型不兼容，请解绑或调整转换模式。');
      }
    }
  }

  const firstInvalid = options.variables.find((v) => Object.keys(nextErrors[v.id] ?? {}).length > 0);
  if (firstInvalid) {
    const firstMsg = Object.values(nextErrors[firstInvalid.id]!).find(Boolean) ?? '变量校验未通过。';
    return {
      ok: false,
      errorsByVariableId: nextErrors,
      firstInvalidId: firstInvalid.id,
      summaryError: `变量“${firstInvalid.name.trim() || firstInvalid.displayName.trim() || '未命名变量'}”：${firstMsg}`,
    };
  }

  return {
    ok: true,
    schema: normalizeGlobalVariableSchema({
      schemaVersion: options.schemaVersion,
      variables: serializedVariables,
      sourceBindings: activeSources,
      targetBindings: activeTargets,
    }),
  };
}
