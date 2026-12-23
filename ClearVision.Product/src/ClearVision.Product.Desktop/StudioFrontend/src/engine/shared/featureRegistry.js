const FEATURE_STATES = Object.freeze({
    AVAILABLE: 'available',
    INTERNAL: 'internal',
    UNAVAILABLE: 'unavailable'
});

const FEATURE_REGISTRY = Object.freeze({
    'storage.pathPicker': Object.freeze({
        id: 'storage.pathPicker',
        state: FEATURE_STATES.UNAVAILABLE,
        enabled: false,
        badge: '暂未接入',
        buttonLabel: '暂未接入',
        title: '目录选择能力暂未接入',
        description: '当前版本暂不支持界面选择目录；请由管理员确认路径后手填，保存时会校验路径是否可访问。'
    }),
    'storage.immediateCleanup': Object.freeze({
        id: 'storage.immediateCleanup',
        state: FEATURE_STATES.UNAVAILABLE,
        enabled: false,
        badge: '暂未开放',
        buttonLabel: '暂未开放',
        title: '过期文件即时清理动作暂未接入',
        description: '当前版本仅支持保存清理策略；如需立即清理，请由管理员在数据目录按保留天数处理。'
    }),
    'operator.autotuneStrategies': Object.freeze({
        id: 'operator.autotuneStrategies',
        state: FEATURE_STATES.INTERNAL,
        enabled: true,
        badge: '内部能力',
        buttonLabel: '查看自动调参策略',
        title: '当前仅开放只读策略查看',
        description: '当前仅开放只读策略查看；任务入口、状态展示和结果应用流程尚未产品化。'
    }),
    'operator.circleSearchV2Tool': Object.freeze({
        id: 'operator.circleSearchV2Tool',
        state: FEATURE_STATES.AVAILABLE,
        enabled: true,
        badge: '已开放',
        buttonLabel: 'Circle Search V2',
        title: 'Circle Search V2 参数区与图上几何编辑已开放',
        description: 'CircleMeasurement 在 CaliperFitV2 方法下启用结构化参数区、搜索环几何编辑和同源 Scene 显示。'
    }),
    'operator.nPointCalibrationWorkbench': Object.freeze({
        id: 'operator.nPointCalibrationWorkbench',
        state: FEATURE_STATES.AVAILABLE,
        enabled: true,
        badge: 'Draft',
        buttonLabel: 'N Point Draft',
        title: 'N 点标定 draft 工作台已开放',
        description: 'NPointCalibration 启用内存态采点、求解、误差可视化和候选 Bundle 导出；正式保存由后续 Goal 接管。'
    }),
    'project.demoCreation': Object.freeze({
        id: 'project.demoCreation',
        state: FEATURE_STATES.AVAILABLE,
        enabled: true,
        badge: '已开放',
        buttonLabel: '示例工程',
        title: 'Demo 工程创建与引导已接入主入口',
        description: '示例工程创建与引导已接入正式入口，可直接调用后端 Demo 工程接口。'
    }),
    'settings.reset': Object.freeze({
        id: 'settings.reset',
        state: FEATURE_STATES.AVAILABLE,
        enabled: true,
        badge: '已开放',
        buttonLabel: '恢复默认设置',
        title: '恢复默认设置会调用真实重置接口',
        description: '恢复默认设置会同时重置系统配置与 AI 模型配置，并回到服务端默认值。'
    })
});

const DEFAULT_FEATURE = Object.freeze({
    id: 'unknown',
    state: FEATURE_STATES.UNAVAILABLE,
    enabled: false,
    badge: '未知状态',
    buttonLabel: '',
    title: '',
    description: ''
});

export function getFeatureMeta(featureId) {
    return FEATURE_REGISTRY[featureId] || DEFAULT_FEATURE;
}

export function isFeatureEnabled(featureId) {
    return getFeatureMeta(featureId).enabled !== false;
}
